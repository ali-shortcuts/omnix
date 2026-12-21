using System;
using System.IO;

// Installer/tab contract tests (v0.1): structural regression checks for the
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
              installer.Contains("-RequireInstalledHost"),
            "maintenance: installer-run scan cannot pass vacuously with zero hosts");
        check(maintenance.Contains("StaleRemovedCount") &&
              installer.Contains("RemoveStaleHostRegistrations"),
            "maintenance/installer: stale registration for unsupported hosts removed");
        check(maintenance.Contains("UniqueInstalledHostCount") &&
              maintAcceptance.Contains("OFFICE-REGISTRATION-MAINTENANCE-002") &&
              maintAcceptance.Contains("Software\\Microsoft\\Office\\$officeHostName\\Addins\\OMNIX"),
            "maintenance acceptance: current TestId and canonical registration path");
        check(task.Contains("Test-TaskBoundToThisInstall") &&
              task.Contains("read-back verification failed"),
            "maintenance task: ownership-bound removal and read-back verification");

        // Dead dev-cert removal path is now live, and only for dev certs.
        check(package.Contains("dev-cert-thumbprint.txt") &&
              package.Contains("classify-dev-cert.ps1") &&
              package.Contains("CERT_MARKER_GUARD"),
            "package: dev-cert thumbprint marker staged via classifier");
        check(installer.Contains("IsHexThumbprint"),
            "installer: cert marker validated as hex before certutil");
        check(installer.Contains("certutil -f -user -delstore"),
            "installer: dev-cert removal is non-interactive (certutil -f)");
        check(installer.Contains("DelTree(ExpandConstant('{app}'), True, True, True)"),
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
        // V)). Quoting it (/DMyAppVersion='0.1-smoke') therefore makes
        // the quote characters part of the value, and every {#...}
        // emission carries them literally: the [Code] appVersion line
        // expanded to '... "v'0.1-smoke",' and Pascal Script aborted at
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
        check(buildBat.Contains("/DMyAppVersion=0.1 installer"),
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
              harnessPs.Contains("PHASE ") && harnessPs.Contains("240000") &&
              harnessPs.Contains("last phase"),
            "harness: pumped bounded gateway waits, phase markers, output preserved on timeout");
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
        check(installer.Contains("StringChange(SafeLine, ExpandConstant('{localappdata}'), '%LOCALAPPDATA%')"),
            "installer: sendable events redact the user-profile path");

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
