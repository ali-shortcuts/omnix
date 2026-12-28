using System;
using System.IO;
using System.Text.RegularExpressions;

// Lane UI/installer/security bug hunt 2026-12-25 03:07 Kabul
// (base 719a17e): backlog = maintenance UNC path replacement +
// remote change cancelling provider test / discarding edits.
// Source-contract checks for the WPF/PowerShell surfaces the Linux
// harness cannot compile or run, plus a pure regex check of the
// extended-UNC canonicalization pattern.
internal static class BughuntUi0307Dec25Tests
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
        check(root != null, "ui0307: repo root found");
        if (root == null) return;
        string settingsCs = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string maintenance = Read(root,
            "build/office-registration-maintenance.ps1");
        string taskScript = Read(root,
            "build/install-maintenance-task.ps1");

        // --- Remote change must not cancel a provider test/load ---
        check(Has(settingsCs, "_externalRefreshPending") &&
              Has(settingsCs, "\"deferred_busy\""),
            "ui0307: external refresh deferred while provider/probe busy");
        check(Has(settingsCs,
                  "if (_providerBusy || _probeBusy)\n            {\n" +
                  "                // LoadFromSettings cancels"),
            "ui0307: RefreshFromExternalChange busy guard before reload");
        check(Has(settingsCs, "FlushPendingExternalRefresh();") &&
              Has(settingsCs,
                  "if (!busy) FlushPendingExternalRefresh();"),
            "ui0307: deferred refresh flushed when operation ends");
        // OnShown (tab switch back) had the same cancel-the-test bug.
        check(Has(settingsCs,
                  "if (remoteChanged) _externalRefreshPending = true;"),
            "ui0307: OnShown does not cancel running test either");

        // --- Remote change must not discard typed edits ---
        check(Has(settingsCs, "_loadedTextBaseline") &&
              Has(settingsCs, "SnapshotDirtyText()") &&
              Has(settingsCs, "RestoreDirtyText(dirtyText,"),
            "ui0307: dirty text edits snapshotted and restored");
        check(Has(settingsCs, "\"standingExcel\"") &&
              Has(settingsCs, "\"customBaseUrl\"") &&
              Has(settingsCs, "\"maxMessages\"") &&
              Has(settingsCs, "\"manualModel\""),
            "ui0307: standing/custom/history/model edits covered");
        check(Has(settingsCs, "CaptureTextBaseline(false);") &&
              Has(settingsCs, "CaptureTextBaseline(busy);"),
            "ui0307: baseline recaptured on load/save (busy-aware)");
        // Provider-scoped restore only for the same provider.
        check(Has(settingsCs,
                  "RestoreDirtyText(dirtyText,\n" +
                  "                string.Equals(providerBefore, " +
                  "_displayedProviderId,"),
            "ui0307: provider fields not cross-assigned on switch");

        // --- Maintenance UNC / extended-path replacement ---
        check(Has(maintenance, "function ConvertFrom-ExtendedPath") &&
              Has(taskScript, "function ConvertFrom-ExtendedPath"),
            "ui0307: both maintenance scripts canonicalize extended paths");
        check(Has(maintenance,
                  "ConvertFrom-ExtendedPath " +
                  "([IO.Path]::GetFullPath($expanded))") &&
              Has(taskScript,
                  "ConvertFrom-ExtendedPath " +
                  "([IO.Path]::GetFullPath($expanded))"),
            "ui0307: Resolve-InstallDir returns canonical form");

        // Pure check of the exact regex the scripts use (PowerShell
        // single-quoted literal == .NET pattern text here).
        var unc = new Regex(@"^\\\\[?.]\\UNC\\(.+)$");
        var drive = new Regex(@"^\\\\[?.]\\([A-Za-z]:\\.*)$");
        check(unc.Match(@"\\?\UNC\server\share\OMNIX").Groups[1].Value
                  == @"server\share\OMNIX" &&
              unc.Match(@"\\.\UNC\srv\sh\OMNIX").Groups[1].Value
                  == @"srv\sh\OMNIX",
            "ui0307: extended/device UNC maps to plain UNC");
        check(drive.Match(@"\\?\C:\OMNIX").Groups[1].Value
                  == @"C:\OMNIX",
            "ui0307: extended drive path maps to plain drive path");
        check(!unc.IsMatch(@"\\server\share\OMNIX") &&
              !drive.IsMatch(@"\\server\share\OMNIX") &&
              !unc.IsMatch(@"C:\OMNIX") &&
              !drive.IsMatch(@"C:\OMNIX"),
            "ui0307: plain UNC/drive paths untouched");
    }
}
