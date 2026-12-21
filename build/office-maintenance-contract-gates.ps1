# OMNIX automatic Office registration maintenance anti-drift contract.
# Structural only. Real Office automatic registration remains a real-machine release gate.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$failures = New-Object System.Collections.Generic.List[string]

function Read-Repo([string]$relative) {
    $path = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        $failures.Add("Missing required file: $relative")
        return ''
    }
    Get-Content -LiteralPath $path -Raw -Encoding UTF8
}
function Need([string]$relative,[string]$needle,[string]$why) {
    $text = Read-Repo $relative
    if (-not $text.Contains($needle)) { $failures.Add("${relative}: missing '$needle' -- $why") }
}
function ForbidRegex([string]$relative,[string]$pattern,[string]$why) {
    $text = Read-Repo $relative
    if ($text -match $pattern) { $failures.Add("${relative}: forbidden pattern '$pattern' -- $why") }
}
function Parse-Ps([string]$relative) {
    $path = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { $failures.Add("Missing: $relative"); return }
    $tok=$null; $err=$null
    [void][System.Management.Automation.Language.Parser]::ParseFile($path,[ref]$tok,[ref]$err)
    foreach ($e in @($err)) { $failures.Add("${relative}: parser error -- $($e.Message)") }
}

$maint = 'build/office-registration-maintenance.ps1'
$task = 'build/install-maintenance-task.ps1'
$installer = 'installer/installer.iss'
$package = 'build/package.ps1'

Parse-Ps $maint
Parse-Ps $task

# Supported Office detection/registration scope.
Need $maint "@('16.0','15.0')" 'maintenance detection must stay within the tested Office 2013+ compatibility generations.'
Need $maint "Name='Excel'" 'Excel detection is required.'
Need $maint "Name='Word'" 'Word detection is required.'
Need $maint "Name='PowerPoint'" 'PowerPoint detection is required.'
Need $maint 'HKCU:\Software\Microsoft\Office\$HostName\Addins\OMNIX' 'VSTO registration must use the Microsoft-documented versionless per-user Office Addins path.'
Need $maint 'Get-LegacyRegistrationPaths' 'old incorrect versioned OMNIX registration must be cleaned safely.'
Need $maint "'LoadBehavior' -Value 3" 'automatic supported VSTO load registration must be repaired.'
Need $maint "New-ItemProperty -LiteralPath `$path -Name 'Manifest'" 'registration must point at the installed signed VSTO manifest.'
Need $maint 'OMNIX.Core.dll is missing' 'maintenance must fail closed if the installed OMNIX payload is incomplete.'
Need $maint 'AuditOnly' 'a read-only diagnostic mode must remain available.'
Need $maint 'never' 'maintenance safety boundary must stay explicit.'
Need $maint 'Trust Center' 'maintenance must explicitly state that Trust Center is untouched.'
Need $maint 'New-Object System.Uri -ArgumentList $path' 'manifest URI construction must remain Windows PowerShell 5.1 compatible.'
Need $maint 'Resolve-InstallDir' 'a relative InstallDir (hosted-runner audit passes .\installer\payload) must be absolutized before System.Uri sees it, or every host fails with Invalid URI.'
Need $maint '$InstallDir = Resolve-InstallDir $InstallDir' 'InstallDir resolution must run before any manifest URI is built.'
Need $maint '[IO.Path]::GetFullPath((Join-Path $InstallDir' 'manifest path must be absolute when handed to System.Uri.'
# Class audit (same defect, every sibling): no script that builds a
# manifest System.Uri, persists a path, or hands a path to a child with
# a different working directory may trust a relative/quoted/%VAR% input.
Need $maint 'undefined environment variable' 'an undefined %VAR% InstallDir must fail closed, not become a literal folder under the current directory.'
Need $maint 'Resolve-OutputPath' 'a relative/quoted/%VAR% OutputPath must be absolutized like InstallDir.'
Need $maint '[IO.Path]::IsPathRooted' 'relative registry InstallRoot/App Paths values must not resolve against the scan current directory.'
Need $maint '[IO.Directory]::CreateDirectory' 'report directory creation must be literal (New-Item -Path wildcard-expands [ ] profile folders).'
Parse-Ps 'build/post-install-verify.ps1'
Need 'build/post-install-verify.ps1' '[IO.Path]::GetFullPath((Join-Path $installDir' 'post-install manifest path must be absolute when handed to System.Uri (relative script invocation).'
Need 'build/post-install-verify.ps1' '$PSScriptRoot' 'post-install install folder must not depend on a possibly-relative MyCommand.Path alone.'
Parse-Ps 'build/install-vsto-trust.ps1'
Need 'build/install-vsto-trust.ps1' '[IO.Path]::GetFullPath($InstallDir)' 'VSTO trust helper must absolutize InstallDir or a relative value resolves twice against its own WorkingDirectory.'
Need $task 'Resolve-InstallDir' 'the maintenance task persists InstallDir in its action; a relative value is dead at logon.'
Need $task '$InstallDir = Resolve-InstallDir $InstallDir' 'task InstallDir resolution must run before the action is built.'
Need $installer 'ManifestUriPrefix' 'a UNC install folder must produce file://server/share, not file://///server (maintenance rewrite would strand uninstall recognition).'
Need $installer 'ManifestFilePath' 'manifest path construction must strip a trailing install-folder backslash (root/UNC-share installs).'
Need $installer 'IsRootedWinPath' 'installer host evidence must not trust relative registry App Paths/InstallRoot values.'

# No Office security/recovery manipulation or arbitrary persistence.
ForbidRegex $maint '(?i)New-ItemProperty[^\r\n]*(DisabledItems|CrashingAddinList|DoNotDisableAddinList)' 'maintenance may not modify shared Office recovery state.'
ForbidRegex $maint '(?i)Remove-Item[^\r\n]*Resiliency' 'maintenance may not delete Office Resiliency.'
ForbidRegex $maint '(?i)HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Run' 'do not replace the transparent scheduled task with a Run-key persistence mechanism.'
ForbidRegex $maint '(?i)Start-Process[^\r\n]*(EXCEL|WINWORD|POWERPNT)' 'background maintenance must not launch Office.'

# Transparent current-user scheduled task, limited privilege only.
Need $task "'OMNIX Office Registration Maintenance'" 'maintenance task needs a stable visible name.'
Need $task 'New-ScheduledTaskTrigger -AtLogOn' 'future Office installs should be detected at user sign-in.'
Need $task '-RunLevel Limited' 'maintenance must never request highest/elevated privileges.'
Need $task '-LogonType Interactive' 'task must remain scoped to the installing interactive user.'
Need $task 'Unregister-ScheduledTask' 'uninstall must be able to remove the maintenance task.'
ForbidRegex $task '(?i)-RunLevel\s+Highest' 'maintenance may not elevate.'
ForbidRegex $task '(?i)(-UserId\s+["'']?(NT AUTHORITY\\SYSTEM|SYSTEM)["'']?|New-ScheduledTaskPrincipal[^\r\n]*SYSTEM)' 'maintenance may not configure the scheduled task to run as SYSTEM.'
ForbidRegex $task '(?i)Register-ScheduledTask[^\r\n]*-Password' 'maintenance must not store a user password.'

# Installer/package integration must be explicit and uninstall-clean.
Need $package 'office-registration-maintenance.ps1' 'maintenance scanner must be packaged.'
Need $package 'install-maintenance-task.ps1' 'maintenance task helper must be packaged.'
Need $installer 'CanonicalRegAddinsFmt' 'installer must use the canonical versionless Office Addins path.'
Need $installer 'Software\Microsoft\Office\%0:s\Addins\OMNIX' 'canonical per-user VSTO path must be encoded directly in installer.'
Need $installer 'LegacyRegAddinsFmt' 'installer must remove old incorrect versioned OMNIX registration.'
Need $installer 'InstallMaintenanceTask' 'installer must attempt transparent background maintenance registration.'
Need $installer 'RunRegistrationMaintenance' 'installer must immediately re-scan/verify current Office hosts.'
Need $installer 'RemoveMaintenanceTask' 'uninstall/reinstall must clean the OMNIX maintenance task.'
Need $installer 'Rescan Office Integration' 'user needs a visible manual repair path if policy blocks the task.'
Need $installer '-ExecutionPolicy RemoteSigned -File ""{app}\office-registration-maintenance.ps1""' 'rescan shortcut must run under the default Restricted execution policy (process-only RemoteSigned, like the installer helpers).'
Need $task '-ExecutionPolicy RemoteSigned -File' 'logon maintenance task must run under the default Restricted execution policy (process-only RemoteSigned; Group Policy still wins).'
Need $installer 'Software\OMNIX\Setup' 'uninstall must remove installer-owned setup state so a stale RuntimeRecoveryRequested flag cannot poison a reinstall.'
Need $installer 'ManifestUriEncoded' 'uninstall must recognise the System.Uri-encoded manifest form maintenance writes for non-ASCII profile folders.'
Need $installer 'Manifest := ManifestUriEncoded(Host);' 'registration must write the fully encoded manifest URI; a literal non-ASCII/bracket profile path is malformed for VSTO and maintenance unescaped comparison would never repair it.'
Need $installer 'current-user' 'installer must disclose current-user background maintenance scope.'
Need $installer 'Office Resiliency state preserved unchanged' 'automatic integration may not bypass Office recovery/security state.'

# Detection parity with the installer (maintenance must never be narrower):
# HKCU App Paths, OfficeNN path evidence, Common InstallRoot, both C2R values.
Need $maint 'Get-OfficeMajorFromPath' 'maintenance must version App Paths hosts from the OfficeNN path segment like the installer.'
Need $maint 'CurrentVersion\App Paths' 'maintenance must read App Paths evidence.'
Need $maint 'Get-HkcuString "Software\Microsoft\Windows\CurrentVersion\App Paths' 'maintenance must read per-user (HKCU) App Paths like the installer.'
Need $maint "'Common'" 'maintenance must read the MSI Common InstallRoot like the installer.'
Need $maint 'VersionToReport' 'maintenance must read Click-to-Run VersionToReport like the installer.'
Need $maint 'ClientVersionToReport' 'maintenance must also accept Click-to-Run ClientVersionToReport.'
Need $maint 'RequireInstalledHost' 'installer-run maintenance must fail instead of passing vacuously with zero hosts.'
Need $installer '-RequireInstalledHost' 'installer must require maintenance to find the hosts it detected.'

# Duplicate/legacy/stale registration is incorrect, repaired, and audited.
Need $maint 'Get-OwnedDuplicateRegistrationPaths' 'maintenance must remove duplicate OMNIX Addins keys left by VSTOInstaller deployment.'
Need $maint 'DuplicateCount' 'registration correctness must include duplicate-key absence.'
Need $maint 'LegacyCount' 'registration correctness must include legacy-key absence.'
Need $maint 'StaleRemovedCount' 'registration for a host with no supported Office must be removed as stale.'
Need $installer 'RemoveDuplicateAddinKeys' 'installer must remove the duplicate Addins key VSTOInstaller creates.'
Need $installer 'RemoveStaleHostRegistrations' 'installer must remove owned registration for hosts no longer supported/installed.'
# Stale-cleanup class audit (PR209: VSTO build registers OMNIX.<Host>
# dev keys for all hosts; AuditOnly on the Office-less runner removed
# nothing and failed every host). One ownership predicate, every HKCU
# Addins root, HKLM audited in both views, CI removal before audit.
Need $maint 'Get-AddinsRootPaths' 'duplicate/stale sweep must walk canonical, legacy and WOW6432Node Addins roots, not only canonical.'
Need $maint 'WOW6432Node\Microsoft\Office\$HostName\Addins' 'WOW6432Node residue root must be swept.'
Need $maint 'Get-MachineRegistrationKeyCount' 'HKLM all-users OMNIX keys must be audited in both registry views, never silently passed.'
Need $maint 'MachineRegistrationCount' 'maintenance report must carry the HKLM key count.'
Need $installer 'RemoveDuplicateAddinKeysInRoot' 'installer duplicate sweep must walk every per-user Addins root.'
Need $installer 'Software\WOW6432Node\Microsoft\Office' 'installer must sweep the WOW6432Node residue root on install/stale/uninstall.'
Need $installer 'Partial own key' 'installer must remove the pair-only canonical key whose Manifest value was lost.'
Need 'build/post-install-verify.ps1' 'all-users (HKLM) OMNIX add-in key exists' 'verify must name HKLM registration as a shape failure.'
Need '.github/workflows/build.yml' 'office-registration-maintenance-stale-removal.json' 'CI must remove stale build registration before the AuditOnly audit.'
Need '.github/workflows/windows-smoke.yml' 'Phase A prep: remove stale build registration' 'smoke must start Phase A from a clean registry.'
Need 'build/check-registration-cleanup.py' '--self-test' 'registration-cleanup gate must stay mutation-tested.'
Need 'build/post-install-verify.ps1' 'Test-RegistrationShape' 'post-install verification must check registration shape, not only COM connect.'
Need 'build/post-install-verify.ps1' 'exit 24' 'registration-shape failure needs its own exit code, distinct from trust-pending.'

# Per-user elevation boundary and trust-pending reporting.
ForbidRegex $installer '(?m)^PrivilegesRequiredOverridesAllowed' 'per-user installer must not offer an admin/all-users override (registration would land under the wrong account).'
Need $installer 'IsAdminInstallMode' 'installer must refuse admin install mode explicitly.'
Need $installer 'InstallTrustPending' 'trust-pending must be reported distinctly from verification failure.'
Need $installer 'Result := 11' 'trust-pending needs its own Setup exit code (11), not FAILED (10).'
Need 'build/install-vsto-trust.ps1' '[switch]$Uninstall' 'uninstall must remove the Microsoft VSTO deployment (ClickOnce/inclusion-list residue).'
Need $installer '-Uninstall -Silent' 'uninstaller must call the VSTO deployment removal helper.'
Need $package 'dev-cert-thumbprint.txt' 'packaging must stage the dev-cert thumbprint marker or uninstall cert cleanup is dead code.'
Need $package 'classify-dev-cert.ps1' 'packaging must classify the publisher certificate before staging a removal marker.'
Need $package 'remove-dev-cert.ps1' 'packaging must stage the verified dev-cert removal helper or uninstall falls back to unverified certutil.'
Parse-Ps 'build/remove-dev-cert.ps1'
Need 'build/remove-dev-cert.ps1' 'verifiedAbsent' 'dev-cert removal must read each store back and prove absence.'
Need 'build/remove-dev-cert.ps1' '[uint32]0x00014000' 'dev-cert removal flags are CERT_SYSTEM_STORE_CURRENT_USER|open-existing (physical current-user only; the logical CurrentUser store inherits LocalMachine copies).'
Need 'build/remove-dev-cert.ps1' '[IntPtr]14, 0, [IntPtr]::Zero, $flags, ($StoreName + ''\.Default'')' 'dev-cert removal opens only the physical .Default member store via CERT_STORE_PROV_PHYSICAL_W (14).'
Need 'build/remove-dev-cert.ps1' "'-f -user -Silent -delstore '" 'certutil fallback is current-user only (-user); without it certutil targets LocalMachine.'
Need 'build/remove-dev-cert.ps1' "@('TrustedPublisher', 'Root')" 'dev-cert removal is allowlisted to TrustedPublisher+Root only, never My.'
ForbidRegex 'build/remove-dev-cert.ps1' "'LocalMachine'" 'per-user uninstall must never open a LocalMachine store.'
ForbidRegex 'build/remove-dev-cert.ps1' "X509Store\(`$StoreName, '(CurrentUser|LocalMachine)'\)" 'logical X509Store open inherits LocalMachine copies; physical .Default only.'
ForbidRegex 'build/remove-dev-cert.ps1' 'CERT_SYSTEM_STORE_LOCAL_MACHINE|0x0002[0-9A-Fa-f]{4}' 'LocalMachine system-store flag (0x00020000 family) must never enter the physical open.'
ForbidRegex 'build/remove-dev-cert.ps1' 'HKLM:|Cert:\\LocalMachine|StoreLocation\]::LocalMachine' 'per-user uninstall must never address LocalMachine via registry, Cert: drive, or StoreLocation enum.'
ForbidRegex 'build/remove-dev-cert.ps1' "Arguments\s*=\s*'(?![^']*-user )[^']*-delstore" 'certutil -delstore without -user deletes from LocalMachine.'
Need 'build/remove-dev-cert.ps1' 'Write-Output $line' 'dev-cert evidence must use the captured success stream (bec20c4 host-stream loss).'
ForbidRegex 'build/remove-dev-cert.ps1' 'Write-Host' 'host-stream evidence never reaches install-debug.log from a hidden child.'
Need $installer 'last trust-store writer' 'cert cleanup must stay after VSTO deployment removal or trust machinery re-adds the publisher.'
ForbidRegex $installer '/C certutil' 'certutil through a cmd shell left the dev certificate behind in PR209 smoke; never again.'
Need $task 'Test-TaskBoundToThisInstall' 'maintenance task removal must be ownership-bound to this installation.'
Need $task 'read-back verification failed' 'maintenance task registration must be verified by reading the task back.'

# Real acceptance stays compatible with Windows PowerShell 5.1 / .NET Framework.
$real = 'tools/office-maintenance-real-acceptance.ps1'
Parse-Ps $real
Need $real 'Get-Sha256Hex' 'real acceptance needs framework-compatible hashing.'
Need $real 'Resolve-InstallDir' 'real acceptance must absolutize InstallDir before System.Uri and the task-action comparison.'
Need $real '[IO.Path]::GetFullPath((Join-Path $InstallDir' 'real acceptance manifest path must be absolute when handed to System.Uri.'
Need $real 'PSObject.Properties[$Name]' 'a partially-written registration key must fail its row under StrictMode, not abort acceptance.'
ForbidRegex $real '\[Convert\]::ToHexString|SHA256\]::HashData' '.NET Core-only hashing APIs must not enter Windows PowerShell 5.1 acceptance.'

if ($failures.Count -gt 0) {
    Write-Host 'OMNIX OFFICE-MAINTENANCE CONTRACT: FAIL' -ForegroundColor Red
    foreach ($f in $failures) { Write-Host " - $f" -ForegroundColor Red }
    exit 1
}
Write-Host 'OMNIX OFFICE-MAINTENANCE CONTRACT: PASS'
Write-Host 'Automatic supported-host registration remains per-user, limited, transparent and Office-security-preserving.'
exit 0
