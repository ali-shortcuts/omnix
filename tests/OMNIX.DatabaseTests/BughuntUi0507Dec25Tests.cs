using System;
using System.IO;

// Lane UI/installer bug hunt 2026-12-25 05:07 Kabul (base b9bc6c3).
// Backlog from ui0407, each verified real in source before fixing:
//  1. older pending dev-cert lines never processed on upgrade
//     (ssPostInstall only handled the previous marker thumbprint;
//     a killed upgrade's older line stayed trusted until uninstall,
//     and with no marker at all pending was never even read)
//  2. duplicate EMPTY OMNIX.<Host> registry key (no values) was
//     neither removed nor counted as residue: false-clean report
//     (installer predicate + maintenance-script mirror alike)
//  3. maintenance task name-fallback force-deleted by name when
//     the helper was missing, with no ownership check: another
//     installation's task (same name, other scanner path) died
//  4. ClickOnce Apps\2.0 deployment residue never probed by
//     final uninstall verification: helper exit 0 with a surviving
//     cache deployment still reported a clean uninstall
// Source-contract checks for the Inno/PowerShell surface the
// Linux harness cannot compile or run.
internal static class BughuntUi0507Dec25Tests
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
        check(root != null, "ui0507dec25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string maint = Read(root,
            "build/office-registration-maintenance.ps1");

        // 1. Every pending line processed on upgrade, not only
        // the previous marker, and not gated on a marker existing.
        check(Has(iss, "procedure ProcessPendingDevCertLines();"),
            "ui0507dec25: pending cert lines have own procedure");
        int postInstall = iss.IndexOf("if CurStep = ssPostInstall then",
            StringComparison.Ordinal);
        int processCall = postInstall < 0 ? -1 : iss.IndexOf(
            "ProcessPendingDevCertLines();", postInstall,
            StringComparison.Ordinal);
        check(processCall > postInstall &&
              !Has(iss, "if PreviousDevCertThumbprint <> '' then\n" +
                        "    begin\n      CurrentCertThumbprint"),
            "ui0507dec25: pending processing not marker-gated");
        int proc = iss.IndexOf(
            "procedure ProcessPendingDevCertLines();",
            StringComparison.Ordinal);
        int loop = proc < 0 ? -1 : iss.IndexOf(
            "for LineIndex := 0 to PendingLines.Count - 1 do", proc,
            StringComparison.Ordinal);
        int dropLine = loop < 0 ? -1 : iss.IndexOf(
            "RemovePendingCertThumbprint(LineThumbprint);", loop,
            StringComparison.Ordinal);
        check(loop > proc && dropLine > loop,
            "ui0507dec25: each pending line removed only per-line");
        check(Has(iss, "PendingLines.Add(PreviousDevCertThumbprint);"),
            "ui0507dec25: previous marker merged into pending list");

        // 2. Empty OMNIX.<Host> duplicate is owned residue in
        // both predicates (values truly absent, not unreadable).
        check(Has(iss, "(CompareText(SubKeyName, 'OMNIX.' + Host) = 0) and") &&
              Has(iss, "empty OMNIX.<Host> duplicate"),
            "ui0507dec25: installer empty OMNIX.<Host> owned");
        check(Has(maint, "$leaf -eq \"OMNIX.$HostName\"") &&
              Has(maint, "empty OMNIX.<Host> duplicate"),
            "ui0507dec25: maintenance empty OMNIX.<Host> owned");

        // 3. Name-fallback delete only after an ownership probe
        // proves the task action points at THIS scanner; another
        // installation's task is kept and recorded as kept.
        check(Has(iss, "function MaintenanceTaskOwnership(): Integer;") &&
              Has(iss, "Get-ScheduledTask -TaskName") &&
              Has(iss, "office-registration-maintenance.ps1"),
            "ui0507dec25: maintenance ownership probe exists");
        int removeTask = iss.IndexOf("procedure RemoveMaintenanceTask();",
            StringComparison.Ordinal);
        int ownership = removeTask < 0 ? -1 : iss.IndexOf(
            "MaintenanceTaskOwnership()", removeTask,
            StringComparison.Ordinal);
        int schtasksDelete = removeTask < 0 ? -1 : iss.IndexOf(
            "'/Delete /TN \"' + MaintenanceTaskName", removeTask,
            StringComparison.Ordinal);
        check(ownership > removeTask && schtasksDelete > ownership,
            "ui0507dec25: ownership checked before name delete");
        check(Has(iss, "MaintenanceTaskKeptForOtherInstall := True;") &&
              Has(iss, "ownership unknown; task left as-is"),
            "ui0507dec25: other/unknown task kept, never force-deleted");

        // 4. ClickOnce cache deployment probed at final verify,
        // bound to this installation's manifest path.
        check(Has(iss, "function ClickOnceOmnixResidue(): Integer;") &&
              Has(iss, "'\\Apps\\2.0'"),
            "ui0507dec25: clickonce Apps 2.0 residue scan exists");
        int verify = iss.IndexOf("procedure VerifyUninstallComplete();",
            StringComparison.Ordinal);
        int clickOnceCall = verify < 0 ? -1 : iss.IndexOf(
            "ClickOnceOmnixResidue() > 0", verify,
            StringComparison.Ordinal);
        check(clickOnceCall > verify &&
              Has(iss, "ClickOnce cache OMNIX deployment remains"),
            "ui0507dec25: clickonce residue reported at verify");
        check(Has(iss, "ManifestFilePath(Hosts[I])") &&
              Has(iss, "OMNIX.EXCEL.VSTO"),
            "ui0507dec25: clickonce scan bound to own manifests");
    }
}
