using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer/localization bug hunt 2026-12-24 07:07 Kabul
// (base d92be08 ui0607): pure-logic checks plus source-contract
// checks for the installer/PowerShell surfaces the Linux harness
// cannot run. Starts from the ui0607 backlog.
internal static class BughuntUi0707Tests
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

    private static string Slice(string text, string start, string end)
    {
        int a = text.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return string.Empty;
        int b = text.IndexOf(end, a + start.Length,
            StringComparison.Ordinal);
        return b < 0 ? text.Substring(a) : text.Substring(a, b - a);
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0707: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string trust = Read(root, "build/install-vsto-trust.ps1");
        string maintenance = Read(root,
            "build/office-registration-maintenance.ps1");
        string verify = Read(root, "build/post-install-verify.ps1");

        // --- Backlog: duplicate OMNIX.* keys false-clean at verify ---
        // VerifyUninstallComplete only probed canonical/legacy/WOW
        // exact names; a surviving owned duplicate (OMNIX.Excel in
        // the canonical root, or any OMNIX.* in a legacy root) was
        // reported as a clean uninstall.
        string verifyFn = Slice(iss, "procedure VerifyUninstallComplete",
            "procedure CurUninstallStepChanged");
        // Union form: v02-final already enumerates owned duplicates
        // per root with the exact key path; ui0707 adds that an
        // existing root that cannot be enumerated is residue too.
        check(Has(verifyFn, "IsOwnedDuplicateAddinKey") &&
              Has(verifyFn,
                  "duplicate OMNIX add-in registration remains: HKCU") &&
              Has(verifyFn, "enumeration failed for HKCU"),
            "ui0707: uninstall verify enumerates duplicate OMNIX.* keys");

        // --- Backlog: registry enumeration error treated as absent ---
        // RegGetSubkeyNames failure (ACL/locked hive) silently
        // exited the duplicate sweep and returned 0 inclusion
        // entries, so both removal and final verify claimed clean.
        string dupSweep = Slice(iss,
            "procedure RemoveDuplicateAddinKeysInRoot",
            "procedure RemoveDuplicateAddinKeys(");
        check(Has(dupSweep, "RegKeyExists(HKCU, RootKey)") &&
              Has(dupSweep, "UninstallWarn"),
            "ui0707: duplicate sweep enumeration failure warns");
        string inclusion = Slice(iss, "function VstoInclusionEntries",
            "procedure VerifyUninstallComplete");
        check(Has(inclusion, "could not be enumerated") &&
              Has(inclusion, "Result := 1"),
            "ui0707: inclusion enumeration failure is residue, not 0");
        // Same class in the maintenance script: SilentlyContinue
        // enumeration made DuplicateCount 0 (Correct / -Remove
        // read-back false-clean), and the HKLM audit swallowed
        // every error into count 0.
        string dupPaths = Slice(maintenance,
            "function Get-OwnedDuplicateRegistrationPaths",
            "function Get-MachineRegistrationKeyCount");
        check(!Has(dupPaths, "-ErrorAction SilentlyContinue") &&
              Has(dupPaths, "-ErrorAction Stop"),
            "ui0707: maintenance duplicate enumeration error surfaces");
        string machine = Slice(maintenance,
            "function Get-MachineRegistrationKeyCount",
            "function Remove-RegistrationPaths");
        check(Has(machine, "throw") &&
              !Has(machine, "catch { }"),
            "ui0707: HKLM audit enumeration error is not count 0");
        check(!Has(verify, "Get-ChildItem -LiteralPath $addinsRoot -ErrorAction SilentlyContinue") &&
              !Has(verify, "Get-ChildItem -LiteralPath $machineRoot -ErrorAction SilentlyContinue"),
            "ui0707: post-install verify enumeration error surfaces");

        // --- Backlog: VSTOInstaller identity / fallback ---
        // Any rooted InstallerPath from the registry (any file
        // name, any folder) was executed; a planted/stale value
        // ran an arbitrary exe as the "Microsoft" installer.
        check(Has(trust, "VSTOInstaller.exe") &&
              Has(trust, "Microsoft Shared") &&
              Has(trust, "Test-VstoInstallerIdentity"),
            "ui0707: VSTOInstaller path identity validated before exec");

        // --- Backlog: mixed evidence-file encodings ---
        // PS 5.1 Add/Set-Content default to ASCII: non-ASCII paths
        // and messages in the verify log / events jsonl / VSTO
        // deployment log were mangled to '?', while the JSON
        // reports beside them are UTF8.
        check(Has(verify, "Add-Content -LiteralPath $log -Value $line -Encoding UTF8") &&
              Has(verify, "-Encoding UTF8"),
            "ui0707: post-install verify log/events written UTF8");
        check(Has(trust, "vsto-deployment.log') -Encoding UTF8") &&
              trust.IndexOf("vsto-deployment.log') -Encoding UTF8",
                  trust.IndexOf("vsto-deployment.log') -Encoding UTF8",
                      StringComparison.Ordinal) + 1,
                  StringComparison.Ordinal) >= 0,
            "ui0707: VSTO deployment log written UTF8");

        // --- Fresh: direction scripts next to fa/en users ---
        // Gurmukhi (Punjabi), Gujarati and Oriya had no strong-LTR
        // letters, so those answers fell back to the UI direction
        // (RTL in a Persian pane). Samaritan, Mandaic and Arabic
        // Extended-B are RTL but had no strong-RTL letters.
        check(!TextDirection.IsRtl("ਪੰਜਾਬੀ", true) &&
              !TextDirection.IsRtl("ગુજરાતી", true) &&
              !TextDirection.IsRtl("ଓଡ଼ିଆ", true),
            "ui0707: Gurmukhi/Gujarati/Oriya LTR direction");
        check(TextDirection.IsRtl("ࠀࠁࠂ", false) &&
              TextDirection.IsRtl("ࡀࡁࡂ", false) &&
              TextDirection.IsRtl("ࡰࡱࡲ", false),
            "ui0707: Samaritan/Mandaic/ArabicExtB RTL direction");
        string rtlRun = BidiText.IsolateRtl("word ࡀࡁࡂ end");
        check(rtlRun.IndexOf('ࡀ') > 0 &&
              rtlRun.IndexOf('\u2067') >= 0 &&
              rtlRun.IndexOf('\u2067') < rtlRun.IndexOf('ࡀ'),
            "ui0707: Mandaic run isolated as RTL in English text");

        // --- Fresh: PATH/cwd command hijack in IsProcessRunning ---
        // Unqualified tasklist/find under cmd /C search the launch
        // cwd first: a planted tasklist.exe beside Setup ran in
        // Setup's context. Every other Exec is {sys}-qualified.
        // Union form: v02-final reads the tasklist probe output
        // directly (no find pipe, fail-closed); ui0707 qualifies
        // the tasklist path itself.
        // Direct {sys} exec, no cmd wrapper: cmd strips first/last
        // quotes of a multi-quote line, mangling the IMAGENAME
        // filter; tasklist errored and the fail-closed probe read
        // every host as running (silent install exit 7).
        check(Has(iss, "ExpandConstant('{sys}\\tasklist.exe')") &&
              !Has(iss, "'/C \"") &&
              !Has(iss, "'/C tasklist") &&
              !Has(iss, "| find"),
            "ui0707: tasklist fully qualified, no cwd hijack");

        // --- Fresh: evidence JSON escape must be pure ASCII ---
        // BugJsonEscape passed non-ASCII through into an ANSI
        // SaveStringToFile write; a Persian username/path became
        // '?' or mojibake in install-events.jsonl, read back as
        // UTF-8 by the bug monitor. \u-escape like noteFa does.
        string escapeFn = Slice(iss, "function BugJsonEscape",
            "function BugSeverity");
        check(Has(escapeFn, "Ord(C) > 127") &&
              Has(escapeFn, "'\\u' + Format('%.4x'"),
            "ui0707: BugJsonEscape unicode-escapes non-ASCII");

        // --- Fresh: duplicate suite runs double-count the total ---
        // Net2037ProviderTests and TrainerTests each ran twice in
        // Program.Main, inflating the headline test count the
        // docs publish.
        string program = Read(root,
            "tests/OMNIX.DatabaseTests/Program.cs");
        // Union form: targeted filters above the sharded full suite
        // legitimately re-run suites; the double-count bug was in
        // the full-suite section, so count only from InShard(0).
        int shardAt = program.IndexOf("if (InShard(0))",
            StringComparison.Ordinal);
        string fullSuite = shardAt >= 0
            ? program.Substring(shardAt) : string.Empty;
        int netRuns = 0, trainerRuns = 0, ui0707Runs = 0, at = 0;
        while ((at = fullSuite.IndexOf("Net2037ProviderTests.Run",
                   at, StringComparison.Ordinal)) >= 0)
        { netRuns++; at++; }
        at = 0;
        while ((at = fullSuite.IndexOf("TrainerTests.Run",
                   at, StringComparison.Ordinal)) >= 0)
        { trainerRuns++; at++; }
        at = 0;
        while ((at = fullSuite.IndexOf("BughuntUi0707Tests.Run",
                   at, StringComparison.Ordinal)) >= 0)
        { ui0707Runs++; at++; }
        check(netRuns == 1 && trainerRuns == 1 && ui0707Runs == 1,
            "ui0707: no suite runs twice in Program.Main");

        // --- Backlog: docs count gate blind spots ---
        // Ungrouped totals (38690 tests) sailed past the scanner,
        // and a red suite step skipped the --test-log gate step,
        // hiding stale docs behind the failure.
        string docsGate = Read(root, "build/check-docs-counts.py");
        string workflow = Read(root,
            ".github/workflows/database-tests.yml");
        // 20-machine form: shards upload their logs with
        // if: always() and the summary job (also always()) runs
        // the --test-log docs gate on the aggregated total, so a
        // red shard still cannot skip the gate. The pre-shard
        // single-machine form gated the step itself with
        // always() && hashFiles('test-output.log').
        bool gateRunsOnRed =
            Has(workflow, "always() && hashFiles('test-output.log')") ||
            (Has(workflow, "if: always()") &&
             Has(workflow, "test-output-shard-") &&
             Has(workflow,
                 "check-docs-counts.py --test-log test-output.log"));
        check(Has(docsGate, "[0-9]{5,}") && gateRunsOnRed,
            "ui0707: docs gate catches ungrouped totals, runs on red");
    }
}
