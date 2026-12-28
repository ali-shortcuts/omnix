using System;
using System.IO;

// Lane UI/installer bug hunt 2026-12-25 03:37 Kabul (base d415023):
// backlog from 03:07 = non-text edit preservation on remote Settings
// refresh + deferred refresh while Settings hidden until OnShown.
// Source-contract checks for the WPF surface the Linux harness
// cannot compile or run.
internal static class BughuntUi0337Dec25Tests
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
        check(root != null, "ui0337: repo root found");
        if (root == null) return;
        string settingsCs = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");

        // --- Non-text edits preserved on remote refresh ---
        check(Has(settingsCs, "_loadedChoiceBaseline") &&
              Has(settingsCs, "SnapshotDirtyChoices()") &&
              Has(settingsCs, "RestoreDirtyChoices(dirtyChoices,"),
            "ui0337: dirty choice edits snapshotted and restored");
        check(Has(settingsCs, "\"preferLocal\"") &&
              Has(settingsCs, "\"visibleSteps\"") &&
              Has(settingsCs, "\"teaching\"") &&
              Has(settingsCs, "\"monitorFullChat\"") &&
              Has(settingsCs, "\"privacy\"") &&
              Has(settingsCs, "\"vision\"") &&
              Has(settingsCs, "\"stepDelay\"") &&
              Has(settingsCs, "\"customApiType\""),
            "ui0337: checkbox/radio/combo/slider edits covered");
        check(Has(settingsCs, "CaptureChoiceBaseline(generalOnly);"),
            "ui0337: choice baseline captured with text baseline");
        // Provider-scoped combo restores only for same provider.
        check(Has(settingsCs,
                  "if (sameProvider &&\n" +
                  "                    dirty.TryGetValue(\"customApiType\""),
            "ui0337: api-type not cross-assigned on provider switch");
        // Theme/language apply+persist immediately: excluded so a
        // newer remote change wins and combo/applied cannot split.
        check(!Has(settingsCs, "\"theme\"") &&
              Has(settingsCs, "Theme and\n        // language are excluded"),
            "ui0337: immediate-apply theme/language excluded by design");

        // --- Deferred refresh while Settings hidden ---
        check(Has(settingsCs, "if (!fromShown && !IsVisible)") &&
              Has(settingsCs, "\"deferred_hidden\""),
            "ui0337: external refresh deferred while hidden");
        check(Has(settingsCs,
                  "if (_externalRefreshPending || remoteChanged)") &&
              Has(settingsCs, "RefreshFromExternalChange(true);"),
            "ui0337: OnShown applies deferred refresh preserving edits");
        check(Has(settingsCs, "IsVisibleChanged +=") &&
              Has(settingsCs, "if (IsVisible) FlushPendingExternalRefresh();"),
            "ui0337: pane reopen flushes deferred refresh");
        check(Has(settingsCs,
                  "_probeBusy || _loading || !IsVisible) return;"),
            "ui0337: busy-end flush stays pending while hidden");
    }
}
