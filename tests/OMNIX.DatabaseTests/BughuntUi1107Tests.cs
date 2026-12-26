using System;
using System.IO;

// Lane UI/installer/localization bug hunt 2026-12-24 11:07 Kabul
// (base f585751 ui1037): backlog + fresh particles. Source
// contracts for WPF/installer surfaces that cannot run on Linux.
internal static class BughuntUi1107Tests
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
        check(root != null, "ui1107: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string issGate = Read(root, "build/check-installer-iss.py");
        string package = Read(root, "build/package.ps1");
        string fallbacks = Read(root, "build/build-with-fallbacks.ps1");
        string sign = Read(root, "build/sign-production.ps1");
        string bat = Read(root, "build/build.bat");
        string buildYml = Read(root, ".github/workflows/build.yml");
        string smokeYml = Read(root, ".github/workflows/windows-smoke.yml");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // Backlog Office-detection divergence: the standard-folder
        // probe used {commonpf32}/{commonpf64} (Common Files), so
        // it never fired -- Office lives under Program Files. The
        // iss gate even banned the correct constants.
        check(Has(iss, "ExpandConstant('{pf32}')") &&
              Has(iss, "ExpandConstant('{pf64}')") &&
              !Has(iss, "commonpf"),
            "ui1107: office folder probe uses Program Files constants");
        check(Has(issGate, "\"pf32\", \"pf64\""),
            "ui1107: iss gate allows pf32/pf64 constants");

        // Backlog: installer took only the first App Paths
        // candidate; a stale Office14 HKLM entry masked a
        // supported HKCU entry the maintenance scan would find.
        check(Has(iss, "function NoteAppPathEvidence") &&
              !Has(iss, "function RegistryAppPath"),
            "ui1107: every App Paths candidate is office evidence");

        // Backlog: InstallRoot was Common/HKLM only in Setup but
        // Common+per-host/HKLM+HKCU in maintenance.
        check(Has(iss, "Leaf := Host") &&
              Has(iss, "'\\' + Leaf + '\\InstallRoot'"),
            "ui1107: per-host and HKCU InstallRoot probed by setup");

        // Backlog: Click-to-Run ClientVersionToReport accepted by
        // maintenance, ignored by Setup.
        check(Has(iss, "ClientVersionToReport"),
            "ui1107: setup reads ClientVersionToReport like maintenance");

        // Backlog VSTO redist: no upper size cap (download could
        // fill disk), bundled Offline copy had no size check.
        check(Has(iss, "Progress > 80000000") &&
              Has(iss, "DownloadedBytes > 80000000") &&
              Has(iss, "FileSize64(VstoExe, DownloadedBytes)"),
            "ui1107: vstor size band enforced download+bundled");

        // Backlog Start Menu: sweep hard-coded userprograms OMNIX
        // recursively (user files deleted, custom /GROUP= and
        // common-programs groups never swept or verified).
        check(Has(iss, "function RemoveStartMenuShortcuts") &&
              Has(iss, "ExpandConstant('{group}')") &&
              Has(iss, "ExpandConstant('{commonprograms}')") &&
              !Has(iss, "RemoveTreeWithRetry(ExpandConstant('{userprograms}')"),
            "ui1107: start menu sweep known shortcuts in all groups");

        // Fresh: upgrade orphan payload files survived forever;
        // previous manifest now drives the sweep.
        check(Has(iss, "OMNIX-payload-manifest.txt") &&
              Has(iss, "PreviousPayloadFiles") &&
              Has(package, "OMNIX-payload-manifest.txt"),
            "ui1107: upgrade deletes dropped payload files via manifest");

        // Backlog stale unsigned artifacts: package staged every
        // dll/config in the handoff and compared only Core.
        check(Has(package, "PAYLOAD_ALLOWLIST_GUARD") &&
              Has(package, "handoffFileHashes") &&
              Has(fallbacks, "Files = $handoffFiles"),
            "ui1107: payload allowlist + per-file handoff hashes");
        // Handoff validated before staging, so a failed package
        // cannot leave a stale payload for manual ISCC reuse.
        check(package.IndexOf("earlyHandoff", StringComparison.Ordinal) >= 0 &&
              package.IndexOf("earlyHandoff", StringComparison.Ordinal) <
              package.IndexOf("Remove-TreeNoFollow $payload",
                  StringComparison.Ordinal),
            "ui1107: handoff identity checked before staging payload");
        check(Has(bat, "del /q \"installer\\Output\\OMNIX-Setup-0.2-Lite.exe\"") &&
              Has(buildYml, "No stale unsigned artifact") &&
              Has(smokeYml, "No stale unsigned artifact"),
            "ui1107: stale installer exe deleted before ISCC");

        // Backlog signtool identity: any signtool.exe on PATH or
        // under env-derived kits root executed unverified.
        // Round-10: identity is not runnability -- a wrong-arch
        // SDK binary under an x64 folder must fall through to
        // the next version / x86 / PATH candidate.
        check(Has(sign, "function Test-SigntoolIdentity") &&
              Has(sign, "OriginalFilename -eq 'signtool.exe'") &&
              Has(sign, "O=Microsoft Corporation") &&
              Has(sign, "ProgramFilesX86") &&
              Has(sign, "function Test-SigntoolRunnable") &&
              Has(sign, "Get-PeMachine") &&
              Has(sign, "0x8664") &&
              !Has(sign, "${env:ProgramFiles(x86)}"),
            "ui1107: signtool identity verified before execution");
        // Fresh: stale OverallPass evidence survived a failed
        // signing run; SizeBytes recorded the unsigned size;
        // already-signed stale artifact could be re-signed.
        check(Has(sign, "Remove-Item -LiteralPath $OutputPath") &&
              Has(sign, "already carries a valid Authenticode") &&
              Has(sign, "SizeBytes = [int64](Get-Item"),
            "ui1107: signing evidence fresh, unsigned-only, signed size");

        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string controller = Read(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string about = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string workspace = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");

        // Backlog doc-controls busy: journal accept/reject and
        // citation navigation ran under a busy request (revert /
        // selection move while the agent writes/reads).
        check(Has(controller, "private bool DocumentControlsBusy()") &&
              Has(controller, "if (DocumentControlsBusy()) return false;"),
            "ui1107: journal/citation controls busy-gated");

        // Backlog status overlay: transient timer killed on
        // Unloaded never restarted (stuck over input after
        // float/dock); stale error survived into the next request;
        // raw provider text rendered without bidi isolation.
        check(Has(chat, "_statusIsError") &&
              Has(chat, "SetStatus(StatusText.Text)") &&
              Has(chat, "StatusDisplayText") &&
              Has(chat, "StripSpoofingControls(message"),
            "ui1107: status overlay restart, clear-on-busy, bidi-safe");

        // Backlog About export refresh: no mutual exclusion
        // between About operations; slow status load overwrote
        // mutation results; already-checked About never refreshed.
        check(Has(about, "TryBeginAboutOperation") &&
              Has(about, "_learningStatusGeneration++") &&
              Has(workspace, "if (wasChecked) EnsureAbout().OnShown();"),
            "ui1107: about shared busy gate + refresh on reopen");

        // Fresh settings: chat/provider busy writers re-enabled
        // each other's controls; Save/Cloudflare/vision/privacy
        // ungated mid-request.
        check(Has(settings, "private void ApplySettingsBusy()") &&
              Has(settings, "!_chatBusy && !_providerBusy") &&
              Has(settings, "CloudflareAccountBox.IsEnabled = enabled") &&
              Has(settings, "SaveButton.IsEnabled = enabled"),
            "ui1107: settings single busy state, full gated set");

        // Fresh: Import .txt and Review Refresh not busy-gated.
        check(Has(chatXaml, "ImportTextMenuItem") &&
              Has(chat, "\"ImportTextMenuItem\"") &&
              Has(chat, "ReviewRefreshButton.IsEnabled = !busy"),
            "ui1107: import txt + review refresh busy-gated");

        // Localization parity stays exact (419 keys, fa+en).
        int enKeys = en.Split(new[] { "x:Key=" },
            StringSplitOptions.None).Length - 1;
        int faKeys = fa.Split(new[] { "x:Key=" },
            StringSplitOptions.None).Length - 1;
        check(enKeys == faKeys && enKeys >= 419,
            "ui1107: localization key parity fa=en (" + enKeys + ")");
    }
}
