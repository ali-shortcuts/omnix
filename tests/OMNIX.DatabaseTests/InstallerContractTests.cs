using System;
using System.IO;

// Installer/tab contract tests (v0.2): structural regression checks for the
// installer audit fixes that cannot execute on Linux (Inno Setup,
// PowerShell registry/task code, real Office). They pin the exact shapes
// the Windows contract gates also enforce, so a silent revert fails here
// first. Real Windows/Office behaviour remains a real-machine gate.
internal static class InstallerContractTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "installer", "installer.iss")) &&
                File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        // Fall back to the working directory (dotnet run from repo root).
        string cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "installer", "installer.iss")))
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
        check(root != null, "installer: repo root located for contract tests");
        if (root == null) return;

        string installer = Read(root, "installer/installer.iss");
        string maintenance = Read(root, "build/office-registration-maintenance.ps1");
        string task = Read(root, "build/install-maintenance-task.ps1");
        string trust = Read(root, "build/install-vsto-trust.ps1");
        string verify = Read(root, "build/post-install-verify.ps1");
        string package = Read(root, "build/package.ps1");
        string uiAcceptance = Read(root, "tools/real-office-ui-acceptance.ps1");
        string maintAcceptance = Read(root, "tools/office-maintenance-real-acceptance.ps1");
        string smoke = Read(root, ".github/workflows/windows-smoke.yml");
        string buildWorkflow = Read(root, ".github/workflows/build.yml");

        // Elevation override vs per-user install.
        check(installer.Contains("UsePreviousAppDir=no") &&
              installer.Contains("DefaultDirName={localappdata}\\Programs\\OMNIX"),
            "installer: default dir is Programs/OMNIX, previous custom dir never reused");
        check(installer.Contains("PrivilegesRequired=lowest"),
            "installer: per-user lowest privileges");
        check(!installer.Contains("PrivilegesRequiredOverridesAllowed=dialog") &&
              !installer.Contains("PrivilegesRequiredOverridesAllowed=commandline"),
            "installer: no admin/all-users elevation override");
        check(installer.Contains("IsAdminInstallMode") &&
              installer.Contains("ELEVATION_BLOCK"),
            "installer: admin install mode refused explicitly");

        // Duplicate Addins keys (dual VSTOInstaller + vstolocal deployment).
        check(installer.Contains("RemoveDuplicateAddinKeys") &&
              installer.Contains("IsOwnedDuplicateAddinKey"),
            "installer: duplicate OMNIX Addins keys removed (ownership-checked)");
        check(maintenance.Contains("Get-OwnedDuplicateRegistrationPaths") &&
              maintenance.Contains("DuplicateCount"),
            "maintenance: duplicate keys make registration incorrect and are repaired");
        check(verify.Contains("Test-RegistrationShape") &&
              verify.Contains("duplicate OMNIX add-in key"),
            "verify: duplicate/legacy registration shape fails verification");
        check(verify.Contains("matchCount"),
            "verify: duplicate OMNIX COMAddIns entries are counted, not hidden");
        check(smoke.Contains("duplicate OMNIX Addins subkeys remain after install"),
            "smoke: duplicate Addins keys fail CI instead of warning");

        // Maintenance detection must not be narrower than the installer.
        check(maintenance.Contains("Get-OfficeMajorFromPath") &&
              maintenance.Contains("Get-HkcuString \"Software\\Microsoft\\Windows\\CurrentVersion\\App Paths"),
            "maintenance: HKCU App Paths + OfficeNN path evidence (installer parity)");
        check(maintenance.Contains("'Common'") &&
              maintenance.Contains("VersionToReport") &&
              maintenance.Contains("ClientVersionToReport"),
            "maintenance: Common InstallRoot + both Click-to-Run version values");
        check(maintenance.Contains("RequireInstalledHost") &&
              installer.Contains("-RequireInstalledHost") &&
              // Round 15: Get-RegistrationState returned an undefined
              // $manifestMatches (StrictMode throw per existing
              // registration, maintenanceOk=no / setup exit 10 in CI
              // Phase B) and the failure hid behind the bare boolean.
              maintenance.Contains("$manifestMatches = Test-ManifestMatches") &&
              installer.Contains("MaintenanceDetail "),
            "maintenance: installer-run scan cannot pass vacuously with zero hosts");
        // Round 15 regressions (CI round 14: maintenanceOk=no,
        // VSTOInstaller identity=False, segment arm starved, docs
        // count 49,390 vs suite 49,385): each fix pinned by its own
        // check so the suite count and the docs claim agree again.
        check(maintenance.Contains("$manifestMatches = Test-ManifestMatches") &&
              maintenance.Contains("ManifestMatches=$manifestMatches"),
            "round15: registration state computes manifestMatches (no StrictMode throw)");
        check(installer.Contains("InstallStage('MaintenanceDetail '") &&
              installer.Contains("office-registration-maintenance.json"),
            "round15: maintenance failure surfaces Failures as a stage marker");
        check(trust.Contains("Microsoft Root Certificate Authority") &&
              trust.Contains("X509Chain"),
            "round15: VSTOInstaller identity accepts Microsoft-root chain, not Status alone");
        check(trust.Contains("sigStatus=") &&
              trust.Contains("Get-VstoInstallerIdentityDetail"),
            "round15: VSTOInstaller probe names signature status and signer");
        check(Read(root, "build/workspace-startup-acceptance.ps1")
                  .Contains("var armTask=Task.Run(()=>gateway.ChatAsync"),
            "round15: segment arms run off the WPF dispatcher (no layout starvation)");
        check(maintenance.Contains("StaleRemovedCount") &&
              installer.Contains("RemoveStaleHostRegistrations"),
            "maintenance/installer: stale registration for unsupported hosts removed");
        // PR209 stale-registration audit: the VSTO build registers
        // OMNIX.<Host> dev keys for all three hosts; on the Office-less
        // runner they are stale, and -AuditOnly removes nothing, so the
        // build audit failed every host and windows-smoke Phase A
        // started polluted. CI must run maintenance repair (stale
        // removal, no Office) before auditing / Phase A, and the
        // cleanup class must cover every root/hive shape: one
        // ownership predicate (exact manifest OR host-vsto manifest OR
        // exact pair; pair-AND-manifest stranded partial keys),
        // duplicate sweeps over canonical+legacy+WOW6432Node roots in
        // maintenance/installer/verify, partial canonical removal in
        // the installer, and HKLM both-views audit (reported, never
        // deleted by per-user paths). Mutation-tested by
        // build/check-registration-cleanup.py --self-test.
        check(maintenance.Contains("Get-AddinsRootPaths") &&
              maintenance.Contains("WOW6432Node\\Microsoft\\Office\\$HostName\\Addins") &&
              maintenance.Contains("Get-MachineRegistrationKeyCount") &&
              maintenance.Contains("MachineRegistrationCount"),
            "maintenance: every HKCU Addins root swept, HKLM audited both views");
        check(!maintenance.Contains("-and\n        $manifest.IndexOf"),
            "maintenance: pair-AND-manifest ownership (partial-key stranding) gone");
        check(installer.Contains("RemoveDuplicateAddinKeysInRoot") &&
              installer.Contains("Software\\WOW6432Node\\Microsoft\\Office") &&
              installer.Contains("Partial own key"),
            "installer: duplicate sweep all roots, partial canonical key removed");
        check(verify.Contains("all-users (HKLM) OMNIX add-in key exists") &&
              verify.Contains("HKCU:\\Software\\WOW6432Node\\Microsoft\\Office\\$hostName\\Addins"),
            "verify: legacy/WOW duplicates + HKLM shape failure");
        check(buildWorkflow.Contains("office-registration-maintenance-stale-removal.json") &&
              buildWorkflow.Contains("stale OMNIX Addins keys remain"),
            "ci: build.yml removes stale build registration before AuditOnly audit");
        check(smoke.Contains("Phase A prep: remove stale build registration") &&
              smoke.Contains("unexpected OMNIX Addins keys created"),
            "ci: smoke Phase A starts clean, asserts no OMNIX* key created");
        string regGate = Read(root, "build/check-registration-cleanup.py");
        check(regGate.Contains("--self-test") && regGate.Contains("MUTATIONS"),
            "registration-cleanup gate present and mutation-tested");
        check(maintenance.Contains("UniqueInstalledHostCount") &&
              maintAcceptance.Contains("OFFICE-REGISTRATION-MAINTENANCE-002") &&
              maintAcceptance.Contains("Software\\Microsoft\\Office\\$officeHostName\\Addins\\OMNIX"),
            "maintenance acceptance: current TestId and canonical registration path");
        check(task.Contains("Test-TaskBoundToThisInstall") &&
              task.Contains("read-back verification failed"),
            "maintenance task: ownership-bound removal and read-back verification");
        // PR209 build job: the hosted-runner audit passes a RELATIVE
        // -InstallDir (.\installer\payload); System.Uri rejects relative
        // paths, so every host failed the stale-registration check with
        // "Invalid URI" even with no Office installed. InstallDir must be
        // absolutized before any manifest URI is built, and the manifest
        // path itself must be absolute at the Uri constructor.
        check(maintenance.Contains("Resolve-InstallDir") &&
              maintenance.Contains("$InstallDir = Resolve-InstallDir $InstallDir") &&
              maintenance.Contains("[IO.Path]::GetFullPath((Join-Path $InstallDir") &&
              maintenance.Contains("New-Object System.Uri -ArgumentList $path"),
            "maintenance: relative InstallDir absolutized before System.Uri (hosted-runner audit)");
        check(maintenance.Contains("InstallDir is empty"),
            "maintenance: empty InstallDir fails closed with a clear message, not per-host Invalid URI");
        // Class audit of the same defect across every sibling script:
        // undefined %VAR% left literal by ExpandEnvironmentVariables,
        // relative OutputPath, relative registry evidence paths, and
        // wildcard-expanded report directories.
        check(maintenance.Contains("undefined environment variable") &&
              maintenance.Contains("Resolve-OutputPath") &&
              maintenance.Contains("[IO.Path]::IsPathRooted") &&
              maintenance.Contains("[IO.Directory]::CreateDirectory"),
            "maintenance: undefined %VAR% fails closed, OutputPath absolutized, registry evidence rooted, literal report dir");
        check(verify.Contains("[IO.Path]::GetFullPath((Join-Path $installDir") &&
              verify.Contains("$PSScriptRoot"),
            "verify: manifest path absolute at System.Uri even when invoked relatively");
        check(maintAcceptance.Contains("Resolve-InstallDir") &&
              maintAcceptance.Contains("[IO.Path]::GetFullPath((Join-Path $InstallDir") &&
              maintAcceptance.Contains("PSObject.Properties[$Name]"),
            "maintenance acceptance: InstallDir absolutized before System.Uri, StrictMode-safe registration reads");
        check(task.Contains("Resolve-InstallDir") &&
              task.Contains("$InstallDir = Resolve-InstallDir $InstallDir"),
            "maintenance task: persisted InstallDir absolutized before the logon action is built");
        check(trust.Contains("[IO.Path]::GetFullPath($InstallDir)"),
            "trust helper: InstallDir absolutized (relative value would resolve twice via WorkingDirectory)");
        check(installer.Contains("ManifestUriPrefix") &&
              installer.Contains("ManifestFilePath") &&
              installer.Contains("IsRootedWinPath"),
            "installer: UNC manifest URI is file://server/share, trailing backslash stripped, registry evidence rooted");

        // Dead dev-cert removal path is now live, and only for dev certs.
        check(package.Contains("dev-cert-thumbprint.txt") &&
              package.Contains("classify-dev-cert.ps1") &&
              package.Contains("CERT_MARKER_GUARD"),
            "package: dev-cert thumbprint marker staged via classifier");
        check(installer.Contains("IsHexThumbprint") &&
              installer.Contains("Result := (Length(S) = 40);") &&
              !installer.Contains("Length(S) = 64"),
            "installer: cert marker is the 40-char SHA1 thumbprint before certutil fallback");
        // PR209 windows-smoke: fire-and-forget certutil through cmd /C
        // left the dev certificate in CurrentUser\TrustedPublisher and
        // nothing read the store back. Removal is now the staged
        // X509Store helper with verified absence in usUninstall (silent
        // uninstall takes the same path), with certutil only as a direct
        // absolute-path -Silent fallback. bec20c4 then proved order is
        // load bearing: the harness seeds only CU TrustedPublisher, yet
        // the cert sat in CU Root after uninstall, so ClickOnce/VSTO
        // trust machinery writes CU stores during deployment handling;
        // removing before VSTOInstaller /Uninstall lets it re-add the
        // cert after verified removal. Cert cleanup runs AFTER the
        // deployment removal, still before files/registry go away.
        string removeDevCert = Read(root, "build/remove-dev-cert.ps1");
        int uninstallAt = installer.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal);
        string uninstallBody = uninstallAt >= 0 ? installer.Substring(uninstallAt) : string.Empty;
        check(installer.Contains("remove-dev-cert.ps1") &&
              uninstallBody.IndexOf("-Uninstall -Silent", StringComparison.Ordinal) >= 0 &&
              uninstallBody.IndexOf("RemoveDevCertificate();", StringComparison.Ordinal) >
              uninstallBody.IndexOf("-Uninstall -Silent", StringComparison.Ordinal) &&
              uninstallBody.IndexOf("RemoveDevCertificate();", StringComparison.Ordinal) <
              uninstallBody.IndexOf("RemoveAddinRegistry();", StringComparison.Ordinal),
            "installer: dev-cert removal runs after VSTO deployment removal (last trust-store writer), before registry sweep");
        // Evidence channel: Write-Host is the host/information stream and
        // need not reach Inno ExecAndLogOutput's stdout pipe from a hidden
        // console-less child (bec20c4 lost every DEV_CERT_REMOVAL line);
        // Write-Output is the proven captured channel, and the helper also
        // appends directly to install-debug.log like other staged helpers.
        check(removeDevCert.Contains("Write-Output $line") &&
              !removeDevCert.Contains("Write-Host") &&
              removeDevCert.Contains("install-debug.log") &&
              removeDevCert.Contains("AppendAllText"),
            "remove-dev-cert: evidence via Write-Output + direct install-debug.log append, never Write-Host");
        check(removeDevCert.Contains("$store.Remove($found[$i])") &&
              !removeDevCert.Contains("foreach ($cert in @($found))") &&
              removeDevCert.Contains("CERT_STORE_PROV_PHYSICAL_W") &&
              removeDevCert.Contains("[IntPtr]14") &&
              removeDevCert.Contains("0x00014000") &&
              removeDevCert.Contains("0x0001C000") &&
              removeDevCert.Contains("scope=physical-current-user-default") &&
              !removeDevCert.Contains("X509Store($StoreName, 'CurrentUser')"),
            "remove-dev-cert: physical CurrentUser .Default only (logical store inherits LocalMachine), indexed removal");
        check(removeDevCert.Contains("FAILED skipped=identity-mismatch") &&
              removeDevCert.Contains("FAILED skipped=invalid-marker"),
            "remove-dev-cert: present-but-unhonourable marker exits nonzero, never a silent skip");
        check(removeDevCert.Contains("Per-store isolation") &&
              installer.Contains("checking dev-cert marker for direct certutil removal"),
            "remove-dev-cert: one store exception never skips the other; helper failure falls through to certutil");
        check(!installer.Contains("/C certutil"),
            "installer: certutil never runs through a cmd shell quoting layer again");
        check(installer.Contains("certutil.exe") &&
              installer.Contains("-f -user -Silent -delstore"),
            "installer: missing-helper fallback is direct certutil -Silent by absolute system path");
        check(removeDevCert.Contains("X509Store") &&
              removeDevCert.Contains("FindByThumbprint") &&
              removeDevCert.Contains("verifiedAbsent"),
            "remove-dev-cert: exact-thumbprint X509Store removal with read-back verification");
        check(removeDevCert.Contains("'TrustedPublisher', 'Root'") &&
              removeDevCert.Contains("CERT_SYSTEM_STORE_CURRENT_USER") &&
              !removeDevCert.Contains("'LocalMachine'") &&
              !removeDevCert.Contains("-addstore"),
            "remove-dev-cert: CurrentUser TrustedPublisher+Root only, never LocalMachine/My, never adds");
        check(removeDevCert.Contains("identity-mismatch") &&
              removeDevCert.Contains("CN=OMNIX") &&
              removeDevCert.Contains("no-dev-cert-marker"),
            "remove-dev-cert: marker bound to bundled self-signed OMNIX.cer; CA/no-marker is a no-op");
        check(package.Contains("'remove-dev-cert.ps1'"),
            "package: dev-cert removal helper staged in payload");
        check(smoke.Contains("foreign publisher certificate was removed by uninstall") &&
              smoke.Contains("physical CurrentUser\\$storeName .Default after uninstall") &&
              smoke.Contains("was removed from LocalMachine\\$storeName by per-user uninstall") &&
              smoke.Contains("complete-removal data directory remains after uninstall"),
            "smoke: foreign + LocalMachine survive, physical CU clean, complete-removal data trees absent");
        check(installer.Contains("RemoveTreeWithRetry(ExpandConstant('{app}'))"),
            "installer: post-uninstall sweep removes install folder residue");
        // Inno constants inside a Pascal brace comment end the comment at
        // the constant's closing brace and abort compilation (CI line 1218
        // "identifier expected"); keep such prose in // comments only.
        check(!installer.Contains("removes {app}") &&
              !installer.Contains("under {localappdata}"),
            "installer: no Inno constants inside brace comments");
        check(package.Contains("'.iss'"),
            "package: installer scripts (.iss) are forbidden payload");

        // Size payload audit (docs/SIZE-AUDIT.md): dead staged script removed,
        // GAC/PIA leak gate, Lite download size sanity, CI delta consistency.
        check(package.Contains("deliberately NOT staged"),
            "package: classify-dev-cert.ps1 runs at packaging time only, not staged dead payload");
        check(package.Contains("PAYLOAD_GAC_GUARD") &&
              package.Contains("Microsoft.Office.Interop.*.dll"),
            "package: GAC/PIA assemblies can never leak into the payload");
        // PR209 windows-smoke: Microsoft.Office.Tools.*.dll reached the
        // payload because the host VSTO references had no <Private> element,
        // so MSBuild copy-localled them on a runner resolving them outside
        // the GAC. Every GAC/framework reference is now explicitly
        // Private=False; Utilities (stock VSTO template) stays Private=True,
        // and both staging steps exclude GAC assemblies by name as well.
        string buildFallbacks = Read(root, "build/build-with-fallbacks.ps1");
        Func<string, string, string, bool> referencePrivate = (text, name, value) =>
        {
            int at = text.IndexOf("Reference Include=\"" + name, StringComparison.Ordinal);
            if (at < 0) return false;
            int end = text.IndexOf("</Reference>", at, StringComparison.Ordinal);
            return end > at && text.Substring(at, end - at)
                .Contains("<Private>" + value + "</Private>");
        };
        foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
        {
            string csproj = Read(root, "src/OMNIX." + host + "/OMNIX." + host + ".csproj");
            check(referencePrivate(csproj, "Microsoft.Office.Tools.v4.0.Framework,", "False") &&
                  referencePrivate(csproj, "Microsoft.VisualStudio.Tools.Applications.Runtime,", "False") &&
                  referencePrivate(csproj, "Microsoft.Office.Tools,", "False") &&
                  referencePrivate(csproj, "Microsoft.Office.Tools.Common,", "False") &&
                  referencePrivate(csproj, "PresentationFramework\"", "False") &&
                  referencePrivate(csproj, "System.Xaml\"", "False"),
                "csproj: " + host + " VSTO/WPF GAC references are explicitly Private=False");
            check(referencePrivate(csproj, "Microsoft.Office.Tools.Common.v4.0.Utilities,", "True"),
                "csproj: " + host + " Utilities stays the sole copy-local VSTO assembly (Private=True)");
        }
        check(referencePrivate(Read(root, "src/OMNIX.Excel/OMNIX.Excel.csproj"),
                  "Microsoft.Office.Tools.Excel,", "False") &&
              referencePrivate(Read(root, "src/OMNIX.Word/OMNIX.Word.csproj"),
                  "Microsoft.Office.Tools.Word,", "False"),
            "csproj: host-specific Tools.Excel/Tools.Word are Private=False");
        string coreCsproj = Read(root, "src/OMNIX.Core/OMNIX.Core.csproj");
        check(referencePrivate(coreCsproj, "PresentationFramework\"", "False") &&
              referencePrivate(coreCsproj, "Microsoft.Office.Interop.Excel,", "False") &&
              referencePrivate(coreCsproj, "Newtonsoft.Json,", "True"),
            "csproj: Core GAC/PIA references Private=False, Newtonsoft.Json Private=True");
        check(package.Contains("'Microsoft.Office.Tools.dll'") &&
              buildFallbacks.Contains("'Microsoft.Office.Tools.dll'") &&
              package.Contains("Test-GacPayloadAssembly") &&
              package.Contains("Excluded GAC/VSTO runtime assembly from payload staging") &&
              package.Contains("lists GAC/PIA assemblie(s) as deployment file(s)"),
            "package: GAC assemblies excluded at staging, manifest codebase guard kept");
        check(buildFallbacks.Contains("Excluded GAC/VSTO runtime assembly from compiled handoff") &&
              buildFallbacks.Contains("Microsoft.Office.Tools.Common.v4.0.Utilities.dll"),
            "handoff: GAC assemblies excluded from compiled-payload, Utilities kept");
        check(installer.Contains("DownloadedBytes < 10000000") &&
              installer.Contains("DownloadTemporaryFile") &&
              installer.Contains("VerifyMicrosoftSignature"),
            "installer: Lite VSTO download keeps size sanity + hash pin + Authenticode check");
        // PR209 windows-smoke "comma expected" (installer.iss line 175,
        // then line 187 after the first fix attempt): an ISCC
        // /D<name>=<value> value is stored as a RAW string, not parsed
        // as an ISPP expression (ISPP ParseDefinition: MakeStr(Value,
        // V)). Quoting it (/DMyAppVersion='0.2-smoke') therefore makes
        // the quote characters part of the value, and every {#...}
        // emission carries them literally: the [Code] appVersion line
        // expanded to '... "v'0.2-smoke",' and Pascal Script aborted at
        // the '0' (col 29). A "" + Copy(..., 1, Len(...)) normalization
        // cannot help -- the quotes are content, not syntax. Contract:
        // callers pass both defines BARE, and installer.iss strips any
        // stray quote characters into *Text forms (StringChange) so a
        // quoted caller still cannot break [Setup] or [Code]. The void
        // OfflineBundle define stays bare, as before.
        check(buildWorkflow.Contains("\"/DMyAppVersion=$ver\"") &&
              buildWorkflow.Contains("\"/DVstoSha256=$vstoSha256\""),
            "ci: build.yml passes bare raw-string ISPP defines (version + VSTO hash pin)");
        check(smoke.Contains("\"/DMyAppVersion=$ver\"") &&
              smoke.Contains("\"/DVstoSha256=$vstoSha256\""),
            "ci: windows-smoke.yml passes bare raw-string ISPP defines (version + VSTO hash pin)");
        string buildBat = Read(root, "build/build.bat");
        check(buildBat.Contains("/DMyAppVersion=0.2 installer"),
            "build.bat: local ISCC version define is bare (raw string, unquoted)");
        check(!buildWorkflow.Contains("/DMyAppVersion='") &&
              !buildWorkflow.Contains("/DVstoSha256='") &&
              !smoke.Contains("/DMyAppVersion='") &&
              !smoke.Contains("/DVstoSha256='") &&
              !buildBat.Contains("/DMyAppVersion='"),
            "ci: no quoted ISPP define remains (quotes would become literal value content, line 187 regression)");
        check(installer.Contains("/DVstoSha256=<hex>") &&
              installer.Contains("stored as a RAW string") &&
              installer.Contains("#define VstoSha256 \"\"") &&
              installer.Contains("'{#VstoSha256Text}'"),
            "installer: hash-pin contract documented bare raw string, empty fallback + use kept");
        check(installer.Contains("#define MyAppVersionText StringChange(StringChange(MyAppVersion, \"'\", \"\"), '\"', '')") &&
              installer.Contains("#define VstoSha256Text StringChange(StringChange(VstoSha256, \"'\", \"\"), '\"', '')"),
            "installer: defines normalized to bare *Text forms by stripping stray quotes once");
        check(!installer.Contains("Copy(MyAppVersion, 1, Len(MyAppVersion))") &&
              !installer.Contains("Copy(VstoSha256, 1, Len(VstoSha256))"),
            "installer: ineffective Copy() normalization gone (quotes are content, Copy preserves them)");
        check(!installer.Contains("{#MyAppVersion}") &&
              !installer.Contains("{#VstoSha256}"),
            "installer: no use site emits a raw command-line define (line 187 comma-expected regression)");
        check(installer.Contains("AppVersion={#MyAppVersionText}") &&
              installer.Contains("OutputBaseFilename=OMNIX-Setup-{#MyAppVersionText}{#VariantSuffix}"),
            "installer: [Setup] version + output filename emit bare version text, no quotes");
        check(installer.Contains("\"appVersion\": \"v{#MyAppVersionText}\"") &&
              installer.Contains("OMNIX-Setup-{#MyAppVersionText}-Offline.exe") &&
              installer.Contains("setup initialized ({#MyAppVersionText}{#VariantSuffix})"),
            "installer: [Code] Pascal strings emit bare version text inside their quotes");
        // PR209: development-license.lic generated + manifest-listed but
        // dropped by staging allowlists; WPF harness STA deadlock/evidence.
        string packagePs = Read(root, "build/package.ps1");
        string fallbacksPs = Read(root, "build/build-with-fallbacks.ps1");
        string harnessPs = Read(root, "build/workspace-startup-acceptance.ps1");
        check(packagePs.Contains("'.lic'") && fallbacksPs.Contains("'.lic'") &&
              packagePs.Contains("PAYLOAD_MANIFEST_GUARD"),
            "payload: .lic staged both steps + manifest completeness guard");
        check(System.IO.File.Exists(System.IO.Path.Combine(root, "build", "development-license.lic")),
            "payload: build/development-license.lic exists for Inno LicenseFile reference");
        check(harnessPs.Contains("WaitPumped(gateway.ChatAsync") &&
              harnessPs.Contains("PHASE ") && harnessPs.Contains("420000") &&
              harnessPs.Contains("last phase"),
            "harness: pumped bounded gateway waits, phase markers, output preserved on timeout");
        // Preflight class audit: every phase bounded (incl. prelude), no
        // naked STA blocking wait, sibling acceptance child runs bounded,
        // quadratic regex sites length-bounded. Mirrors
        // build/check-harness-preflight.py (local preflight gate).
        int getResultSites = 0, scanAt = 0;
        while ((scanAt = harnessPs.IndexOf("GetAwaiter().GetResult()", scanAt,
                   StringComparison.Ordinal)) >= 0) { getResultSites++; scanAt++; }
        check(getResultSites == 2 && !harnessPs.Contains(".Wait()") &&
              harnessPs.Contains("PhaseBounded(\"Prelude\"") &&
              !harnessPs.Contains("Phase(\"") &&
              harnessPs.Contains("415000") && harnessPs.Contains("WaitForExit(120000)"),
            "harness preflight: all phases bounded, GetResult only inside pumped waits, csc bounded");
        string runtimePolicyPs = Read(root, "build/runtime-policy-acceptance.ps1");
        string setupPsPs = Read(root, "build/setup-powershell-acceptance.ps1");
        check(runtimePolicyPs.Contains("WaitForExit(120000)") &&
              setupPsPs.Contains("WaitForExit(120000)") &&
              !runtimePolicyPs.Contains("-Wait -PassThru") &&
              !setupPsPs.Contains("-Wait -PassThru"),
            "harness preflight: ISCC/installer acceptance runs bounded, no Start-Process -Wait");
        // PR209 c5d45a2: embedded C# was clean C# 5; the Start-Process
        // csc wrapper discarded compiler output and read a possibly
        // $null ExitCode under PS5.1, throwing anonymously. Pin the
        // captured-output invocation on all three child-run sites.
        check(!harnessPs.Contains("Start-Process (Join-Path") &&
              harnessPs.Contains("'/langversion:5'") &&
              harnessPs.Contains("RedirectStandardOutput") &&
              harnessPs.Contains("::error title=WPF harness csc compile") &&
              harnessPs.Contains("compile input missing"),
            "harness: csc output captured+annotated, langversion pinned, refs checked, no Start-Process");
        check(!runtimePolicyPs.Contains("Start-Process $File") &&
              !setupPsPs.Contains("Start-Process $File") &&
              runtimePolicyPs.Contains("ReadToEndAsync") &&
              setupPsPs.Contains("ReadToEndAsync"),
            "harness preflight: ISCC/installer child output captured, exit code trustworthy");
        // PR209 c5d45a2: IntToHex is Delphi SysUtils, never registered
        // in Inno Pascal Script (ISCC abort line 840); Format %.2x is.
        check(installer.Contains("Format('%.2x', [B])") &&
              !installer.Contains("IntToHex(B"),
            "installer: percent-encoding uses registered Format %.2x, not Delphi IntToHex");
        // {pf32}/{pf64} are Program Files; {commonpf*} is Common
        // Files -- probing it for OfficeNN never fired (ui1107).
        check(installer.Contains("HighSurrogate") &&
              installer.Contains("'{pf32}'") &&
              installer.Contains("'{pf64}'") &&
              !installer.Contains("commonpf"),
            "installer: Office detection uses Program Files pf32/pf64, never Common Files commonpf");
        string redactorCs = Read(root, "src/OMNIX.Core/Logging/LogRedactor.cs");
        string formulaCs = Read(root, "src/OMNIX.Core/Agent/Database/FormulaCatalog.cs");
        string markdownCs = Read(root, "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        check(!redactorCs.Contains("[A-Za-z0-9]+[_-])*") &&
              redactorCs.Contains("[A-Za-z0-9]{1,32}[_-]){0,8}") &&
              formulaCs.Contains("Linear scanner, fail-closed") && !formulaCs.Contains("[A-Z0-9") &&
              markdownCs.Contains("[^\\[\\]]{1,500}"),
            "harness preflight: quadratic regex sites stay length-bounded");
        check(buildWorkflow.Contains("deltaVsVsto") &&
              buildWorkflow.Contains("liteWarn"),
            "ci: Offline-Lite delta consistency gate and Lite warn threshold present");
        check(smoke.Contains("_iu*.tmp") && smoke.Contains("install directory not empty after uninstall") &&
              smoke.Contains("OMNIX clean-removal failure") &&
              smoke.Contains("ProcessName -like 'OMNIX*'") &&
              smoke.Contains("still running 120s after uninstall"),
            "smoke: waits for Inno uninstall clone/OMNIX process, asserts recursive clean removal, annotates failure");

        // VSTO trust pending is not a FAILED install.
        check(installer.Contains("InstallTrustPending") &&
              installer.Contains("TRUST_PENDING") &&
              installer.Contains("Result := 11"),
            "installer: trust-pending reported with exit 11, not FAILED exit 10");
        check(verify.Contains("exit 24") && verify.Contains("exit 21"),
            "verify: shape failure (24) distinct from not-connected (21)");
        check(smoke.Contains("verified=yes trustPending=yes deploymentOk=no") &&
              smoke.Contains("verified=no trustPending=no deploymentOk=yes"),
            "smoke: Phase B accepts exactly the coherent exit 10 / trust-pending exit 11 outcomes");

        // Dual deployment residue removed on uninstall.
        check(trust.Contains("[switch]$Uninstall") && trust.Contains("'/Uninstall'"),
            "trust helper: Microsoft VSTO deployment removal mode");
        check(installer.Contains("-Uninstall -Silent"),
            "uninstaller: VSTO deployment (ClickOnce/inclusion list) removed");
        check(trust.Contains("$failures+=($_.Exception.Message)"),
            "trust helper: every host attempted, failures aggregated");

        // Tab auto-select: logged in every host, proven before manual click.
        foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
        {
            string ribbon = Read(root, "src/OMNIX." + host + "/OmnixRibbon.cs");
            check(ribbon.Contains("ActivateTab(\"OmnixTab\")") &&
                  ribbon.Contains("tab auto-select requested") &&
                  ribbon.Contains("tab auto-select FAILED"),
                "tab: " + host + " auto-selects OMNIX tab and logs outcome");
        }
        check(uiAcceptance.Contains("RibbonTabAutoSelected") &&
              uiAcceptance.Contains("Test-UiElementSelected $tab") &&
              uiAcceptance.Contains("ControlType]::TabItem"),
            "tab proof: IsSelected read on the TabItem before manual activation");
        // Pre-managed evidence: Setup snapshot survives managed code never loading.
        check(installer.Contains("WritePreManagedEvidence") &&
              installer.Contains("pre-managed-evidence.json") &&
              installer.Contains("omnix-pre-managed-evidence"),
            "installer: pre-managed evidence snapshot written by Setup");
        check(installer.Contains("'install_in_progress'") &&
              installer.Contains("'installed_verified'") &&
              installer.Contains("'installed_trust_pending'") &&
              installer.Contains("'verification_failed'") &&
              installer.Contains("'blocked_elevation'") &&
              installer.Contains("'blocked_compat_gate'"),
            "installer: evidence outcomes cover progress/verified/trust/failed/blocked");
        check(installer.Contains("RegistrationEvidence") &&
              installer.Contains("manifestKind") &&
              installer.Contains("loadBehavior"),
            "installer: evidence carries per-host registration read-back");
        check(installer.Contains("tsLocal") && !installer.Contains("\"tsUtc\":\""),
            "installer: local timestamps labelled tsLocal, not tsUtc");
        check(installer.Contains("install-events.jsonl.1") ||
              installer.Contains("EventsFile + '.1'"),
            "installer: install-events rotates instead of growing forever");
        check(installer.Contains("SafeLine := RedactProfilePaths(Line)") &&
              installer.Contains("function ReplaceCI") &&
              installer.Contains("S := ReplaceCI(S, Path, Placeholder)") &&
              installer.Contains("RedactOnePath(S, ExpandConstant('{localappdata}')") &&
              installer.Contains("RedactOnePath(S, UserProfilePath()") &&
              !installer.Contains("{userprofile}"),
            "installer: sendable events redact the user-profile path");
        // PR209 windows-smoke, ISCC 6.7.1 line 223 col 68 "Type
        // mismatch": Pascal Script FileSize takes var Integer, while
        // EventsSize is Int64; the Int64 form is FileSize64 (since
        // Inno Setup 6.1). Var parameters must match exactly, so the
        // 32-bit call can never compile against an Int64 variable.
        check(installer.Contains("EventsSize: Int64") &&
              installer.Contains("FileSize64(EventsFile, EventsSize)"),
            "installer: events rotation uses FileSize64 for its Int64 size (line 223 type mismatch)");
        // Same audit class, pinned: no bare FileSize( call remains,
        // and the other typed var-parameter support calls keep their
        // exact declared types (RegQueryDWordValue -> Cardinal,
        // Exec/ShellExec -> Integer ResultCode).
        check(!installer.Contains("FileSize(") &&
              installer.Contains("LoadBehavior: Cardinal") &&
              installer.Contains("LoadReadBack: Cardinal") &&
              installer.Contains("RecoveryRequested: Cardinal"),
            "installer: no 32-bit FileSize call remains; DWord var params stay Cardinal");

        // Preflight class audit (PR209 sequential ISCC failures): a local
        // gate simulates ISPP expansion (Lite/Offline x 0.1/0.2-smoke,
        // quoted-caller regression, defaults) and checks every Pascal
        // Script call against its Inno Setup 6.7.1 signature (arg count,
        // exact var-parameter types, concatenation/IntToStr types,
        // begin/end balance, brace-comment nesting, line-initial '#',
        // non-ASCII [Code] literals, unknown support functions,
        // use-before-declaration) so the next Windows ISCC run confirms
        // instead of discovering the next line. Mutation-tested against
        // each historical failure class.
        string issGate = Read(root, "build/check-installer-iss.py");
        check(issGate.Contains("lite-smoke") && issGate.Contains("offline-release") &&
              issGate.Contains("lite-quoted-caller") && issGate.Contains("default-no-defines") &&
              issGate.Contains("FORBIDDEN_CALLS") && issGate.Contains("EVENT_SIGNATURES"),
            "installer preflight: ISPP-expansion + Pascal-shape gate covers both variants/versions");
        bool issGateRan = false;
        bool issGatePassed = false;
        foreach (string python in new[] { "python3", "python" })
        {
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(python,
                    "\"" + Path.Combine(root, "build", "check-installer-iss.py") + "\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using (var proc = System.Diagnostics.Process.Start(start))
                {
                    string output = proc.StandardOutput.ReadToEnd() +
                                    proc.StandardError.ReadToEnd();
                    proc.WaitForExit(60000);
                    issGateRan = true;
                    issGatePassed = proc.ExitCode == 0 && output.Contains("OK: installer.iss");
                }
                break;
            }
            catch { /* interpreter not present; try the next name */ }
        }
        check(issGateRan ? issGatePassed : issGate.Length > 0,
            issGateRan
                ? "installer preflight: gate passes on the current installer.iss"
                : "installer preflight: gate present (python unavailable here, markers only)");
        // SaveStringToFile takes AnsiString: a literal Persian [Code]
        // string would mangle to '?' on non-Persian ANSI codepages, so
        // the evidence noteFa is JSON \u-escaped (pure ASCII in file,
        // decoded by every JSON reader).
        check(installer.Contains("\\u0627\\u06cc\\u0646") &&
              installer.Contains("SaveStringToFile takes an"),
            "installer: evidence noteFa is JSON unicode-escaped, not an AnsiString-mangled literal");
        // Surrogate-pair look-ahead must not index past the string end
        // regardless of boolean evaluation order.
        check(installer.Contains("NextCode := Ord(P[I + 1])") &&
              !installer.Contains("Ord(P[I + 1]) >= $DC00"),
            "installer: manifest URI surrogate check reads look-ahead before testing");
        // Repo-wide same-pattern sweep: only the two known .iss files,
        // every ISCC define bare, no FileSize( outside this test's pins.
        string[] issFiles = Directory.GetFiles(root, "*.iss", SearchOption.AllDirectories);
        int repoIssCount = 0;
        foreach (string issFile in issFiles)
        {
            string normalized = issFile.Replace('\\', '/');
            if (!normalized.Contains("/.git/") &&
                !normalized.Contains("/build/artifact/") &&
                !normalized.Contains("/bin/") && !normalized.Contains("/obj/"))
                repoIssCount++;
        }
        check(repoIssCount == 2,
            "installer: exactly installer.iss + runtime-policy.iss in the repo");
        check(!installer.Contains("LicenseFile="),
            "installer: no LicenseFile directive (the .lic is payload, not an Inno license page)");

        // Diagnose tool must query the canonical registration path.
        string diagnose = Read(root, "tools/OMNIX-Diagnose.bat");
        check(diagnose.Contains("Office\\%%H\\Addins\\OMNIX") &&
              diagnose.Contains("pre-managed-evidence.json") &&
              diagnose.Contains("omnix-bugs.json"),
            "diagnose: canonical Addins path + evidence/bug file sections");
        check(!diagnose.Contains("Registry: Excel 16.0 Addins"),
            "diagnose: no longer reports correct installs as KEY NOT FOUND");

        // Timing/provider samples are wired in production, not just defined.
        string gateway = Read(root, "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("RecordProviderSample(provider.Info.Id"),
            "diagnostics: provider samples recorded on gateway success/failure");
        foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
        {
            string addin = Read(root, "src/OMNIX." + host + "/ThisAddIn.cs");
            string ribbon = Read(root, "src/OMNIX." + host + "/OmnixRibbon.cs");
            check(addin.Contains("RecordTiming(\"startup_") &&
                  addin.Contains("FlushPendingSave()") &&
                  addin.Contains("BugMonitor.FlushPending()"),
                "diagnostics: " + host + " startup timing + shutdown flush");
            check(ribbon.Contains("RecordTiming(\"ribbon_load\""),
                "diagnostics: " + host + " ribbon load timing");
        }

        int proofAt = uiAcceptance.IndexOf("RibbonTabAutoSelected = Test-UiElementSelected", StringComparison.Ordinal);
        int manualAt = uiAcceptance.IndexOf("Activate-UiElement $tab", StringComparison.Ordinal);
        check(proofAt >= 0 && manualAt > proofAt,
            "tab proof: auto-select state captured before any manual activation");
    }
}
