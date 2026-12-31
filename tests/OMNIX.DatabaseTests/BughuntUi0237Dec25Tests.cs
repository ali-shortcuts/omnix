using System;
using System.IO;

// Lane UI/installer/security bug hunt 2026-12-25 02:37 Kabul.
// Source contracts for Pascal/WPF/PowerShell surfaces that cannot
// run on Linux, plus the fa/en parity gate.
internal static class BughuntUi0237Dec25Tests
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

    private static int Count(string text, string needle)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(needle, at,
                    StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }
        return count;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0237d25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string learning = Read(root,
            "src/OMNIX.Core/Agent/Database/LearningService.cs");
        string certHelper = Read(root, "build/remove-dev-cert.ps1");
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Journal Accept/Reject + citation chip focus: deciding
        // disabled the focused button (focus dropped to nowhere);
        // fa/en rebuilds Children.Clear()-ed the focused row/chip.
        check(Has(bubble, "_journalPanel.IsKeyboardFocusWithin") &&
              Has(bubble, "_citationsPanel.IsKeyboardFocusWithin"),
            "ui0237d25: journal/citation rebuild captures focus");
        check(Has(bubble, "stateText.Focusable = true") &&
              Has(bubble, "accept.IsKeyboardFocused") &&
              Has(bubble, "reject.IsKeyboardFocused"),
            "ui0237d25: journal decision re-homes focus to state");

        // --- Idle Ctrl+C copy range: range copy lived only on
        // MessagesScroll; focus on the top row/model selector made
        // idle Ctrl+C copy nothing while the range stayed lit.
        // Pane-wide now, but never hijacking a focused text field.
        check(Has(chat, "TryIdleRangeCopy(e)") &&
              Has(chat, "CopySelectionRange(e)"),
            "ui0237d25: idle Ctrl+C copies range pane-wide");
        check(Has(chat, "FindAncestor<PasswordBox>(focused)"),
            "ui0237d25: idle range copy never hijacks text fields");

        // --- Tampered previous manifest orphan sweep: a planted
        // unins000.exe/.dat (or dev-cert record/helper) line was
        // deleted by the upgrade sweep, stranding uninstall/trust.
        check(Has(iss, "function IsProtectedInstallFile(") &&
              Has(iss, "IsProtectedInstallFile(OrphanName)"),
            "ui0237d25: orphan sweep protects installer-owned files");
        check(Has(iss, "'unins'") &&
              Has(iss, "'dev-cert-thumbprint.pending.txt'") &&
              Has(iss, "'remove-dev-cert.ps1'"),
            "ui0237d25: unins*/cert records protected from sweep");

        // --- Pending/rotated cert deletion identity: any hex
        // thumbprint in the pending file / previous marker was
        // certutil-deleted with no identity check, unlike the
        // current marker (helper-verified self-signed CN=OMNIX).
        check(Has(certHelper, "[string]$Thumbprint") &&
              Has(certHelper, "identity-mismatch-pending"),
            "ui0237d25: cert helper identity-checks pending thumbprint");
        check(Count(iss, " -Thumbprint '") == 2 &&
              !Has(iss, "' ' + PreviousDevCertThumbprint") &&
              !Has(iss, "' ' + PendingThumbprint"),
            "ui0237d25: rotated/pending cert removal via helper only");

        // --- Two-stage Settings save: SaveProviderFields persisted
        // (stage 1) before SaveGeneralFields+SaveExplicit, so a
        // stage-2 failure reported SaveFailed over a half-write.
        check(Has(settings, "private bool SaveProviderFields(bool persist,") &&
              Count(settings, "SaveProviderFields(false") == 2,
            "ui0237d25: settings save is single-stage");
        check(Has(settings, "if (persist) SettingsManager.Instance.Save();"),
            "ui0237d25: provider fields persist only when asked");

        // --- Knowledge-pack download overall timeout: 20s covered
        // headers + each read, so a slow-drip body (up to the 6MB
        // cap) could hang the About update check indefinitely.
        check(Has(learning, "overallDeadline") &&
              Has(learning, "knowledge pack download timed out"),
            "ui0237d25: knowledge-pack fetch has overall deadline");

        check(Count(en, "x:Key=\"") == 410 &&
              Count(fa, "x:Key=\"") == 410,
            "ui0237d25: fa/en key parity 410=410");
    }
}
