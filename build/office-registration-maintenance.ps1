# OMNIX Office registration maintenance
#
# IMPORTANT: VSTO application-level add-ins are discovered under:
#   HKCU\Software\Microsoft\Office\<Application>\Addins\<AddinId>
# They are NOT registered under Office\16.0\... or Office\15.0\...
# See Microsoft VSTO deployment documentation.
#
# This script is user-authorized and per-user. It scans only Excel/Word/PowerPoint
# installation evidence and repairs ONLY OMNIX-owned HKCU registration (canonical,
# legacy versioned and duplicate keys under every per-user Addins root, including
# the WOW6432Node residue root). OMNIX-shaped HKLM (all-users) registration is
# audited and reported in both registry views but never deleted here: this
# limited per-user task must not elevate, and an administrator must remove an
# all-users deployment. It never
# clears Office Resiliency/DisabledItems, changes Trust Center, launches Office,
# elevates, reads documents, or touches provider credentials.
#
# Detection deliberately mirrors (and is a superset of) the installer's
# DetectHostOffice in installer/installer.iss: App Paths in HKLM (both
# registry views) and HKCU with the OfficeNN path segment as version
# evidence, standard Office16/Office15 folders, MSI Common and per-host
# InstallRoot keys in every view, and Click-to-Run VersionToReport /
# ClientVersionToReport to version a host executable in a custom folder.
# A host counts only with positive Office 2013+ (major >= 15) evidence;
# an older Office side-by-side never registers. If this detection were
# narrower than the installer's, the logon task would silently skip hosts
# Setup registered, and stale registration would never be repaired.

[CmdletBinding()]
param(
    # Defaults are resolved after binding, not in the param defaults:
    # "$env:LOCALAPPDATA\Programs\OMNIX" with LOCALAPPDATA unset becomes
    # the root-relative "\Programs\OMNIX", which -Remove would derive a
    # manifest URI for and then pass having removed nothing, and the
    # report would be written to \OMNIX\logs on the current drive.
    [string]$InstallDir = '',
    [string]$OutputPath = '',
    [switch]$AuditOnly,
    [switch]$Remove,
    [switch]$RequireInstalledHost,
    [switch]$Quiet
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$SupportedVersions = @('16.0','15.0')
$Hosts = @(
    [pscustomobject]@{ Name='Excel'; Exe='EXCEL.EXE' },
    [pscustomobject]@{ Name='Word'; Exe='WINWORD.EXE' },
    [pscustomobject]@{ Name='PowerPoint'; Exe='POWERPNT.EXE' }
)

function Open-Hklm([Microsoft.Win32.RegistryView]$View) {
    [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $View)
}

function Get-HklmStrings([string]$SubKey, [string]$ValueName) {
    $values = @()
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64,[Microsoft.Win32.RegistryView]::Registry32)) {
        $base = $null; $key = $null
        try {
            $base = Open-Hklm $view
            $key = $base.OpenSubKey($SubKey, $false)
            if ($null -ne $key) {
                $value = [string]$key.GetValue($ValueName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                if (-not [string]::IsNullOrWhiteSpace($value)) { $values += $value.Trim('"') }
            }
        } catch { }
        finally {
            if ($null -ne $key) { $key.Dispose() }
            if ($null -ne $base) { $base.Dispose() }
        }
    }
    $values
}

function Get-HklmString([string]$SubKey, [string]$ValueName) {
    $values = @(Get-HklmStrings $SubKey $ValueName)
    if ($values.Count -gt 0) { return $values[0] }
    $null
}

function Get-HkcuString([string]$SubKey, [string]$ValueName) {
    $key = $null
    try {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SubKey, $false)
        if ($null -eq $key) { return $null }
        $value = [string]$key.GetValue($ValueName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ([string]::IsNullOrWhiteSpace($value)) { return $null }
        $value.Trim('"')
    } catch { $null }
    finally { if ($null -ne $key) { $key.Dispose() } }
}

function Get-OfficeMajorFromVersion([string]$Version) {
    if ([string]::IsNullOrWhiteSpace($Version)) { return 0 }
    $head = ($Version.Trim() -split '\.')[0]
    $major = 0
    if ([int]::TryParse($head, [ref]$major) -and $major -gt 0) { return $major }
    0
}

function Get-OfficeSegmentMajor([string]$Segment) {
    if ($Segment -match '^(?i)Office([0-9]+)$') {
        $major = [int]$Matches[1]
        if ($major -gt 0 -and $major -le 30) { return $major }
    }
    0
}

function Get-OfficeMajorFromPath([string]$Path) {
    # Mirrors OfficeMajorFromPath in installer/runtime-policy.iss: only the
    # folder directly containing the executable (or a trailing OfficeNN
    # folder) is evidence ('...\root\Office16\EXCEL.EXE' -> 16). An
    # ancestor folder merely named Office16 (profile, backup tree) must
    # not make a custom/older install look supported.
    if ([string]::IsNullOrWhiteSpace($Path)) { return 0 }
    $segments = @($Path.Trim().Trim('"') -split '[\\/]' | Where-Object { $_ -ne '' })
    for ($i = $segments.Count - 1; $i -ge 0; $i--) {
        $major = Get-OfficeSegmentMajor $segments[$i]
        if ($major -gt 0) { return $major }
        if ($i -eq 0) { break }
        return (Get-OfficeSegmentMajor $segments[$i - 1])
    }
    0
}

function Get-KnownOfficeExePaths([string]$Version, [string]$Exe) {
    $folder = if ($Version -eq '16.0') { 'Office16' } else { 'Office15' }
    $paths = @()
    foreach ($root in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $paths += (Join-Path $root ("Microsoft Office\root\$folder\$Exe"))
        $paths += (Join-Path $root ("Microsoft Office\$folder\$Exe"))
    }
    $paths
}

function Get-InstallRootExeCandidates([string]$Version, $OfficeHost) {
    # Both the installer's Common\InstallRoot and the per-host
    # <Host>\InstallRoot, in HKLM (both views) and HKCU. Every candidate
    # is tried: a stale first value must not mask a valid later one.
    $candidates = @()
    foreach ($leaf in @('Common', $OfficeHost.Name)) {
        $roots = @()
        $roots += @(Get-HklmStrings "SOFTWARE\Microsoft\Office\$Version\$leaf\InstallRoot" 'Path')
        $hkcuRoot = Get-HkcuString "Software\Microsoft\Office\$Version\$leaf\InstallRoot" 'Path'
        if (-not [string]::IsNullOrWhiteSpace($hkcuRoot)) { $roots += $hkcuRoot }
        foreach ($root in $roots) {
            if ([string]::IsNullOrWhiteSpace($root)) { continue }
            $expanded = [Environment]::ExpandEnvironmentVariables($root.Trim().Trim('"'))
            # A relative registry path would resolve against whatever
            # directory this scan happens to run from (repo root in CI,
            # System32 at logon): nondeterministic host evidence. Only a
            # rooted path counts, exactly as a rooted manifest URI does.
            if (-not [IO.Path]::IsPathRooted($expanded)) { continue }
            $candidates += (Join-Path $expanded $OfficeHost.Exe)
        }
    }
    $candidates
}

function Get-AppPathCandidates($OfficeHost) {
    $candidates = @()
    $candidates += @(Get-HklmStrings "SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\$($OfficeHost.Exe)" '')
    $hkcuPath = Get-HkcuString "Software\Microsoft\Windows\CurrentVersion\App Paths\$($OfficeHost.Exe)" ''
    if (-not [string]::IsNullOrWhiteSpace($hkcuPath)) { $candidates += $hkcuPath }
    @($candidates | ForEach-Object { [Environment]::ExpandEnvironmentVariables($_.Trim().Trim('"')) } |
        Where-Object { [IO.Path]::IsPathRooted($_) } | Select-Object -Unique)
}

function Get-ClickToRunMajor {
    # The installer reads VersionToReport; older/other C2R registrations
    # expose ClientVersionToReport. Accept either, both registry views.
    foreach ($valueName in @('VersionToReport','ClientVersionToReport')) {
        foreach ($value in @(Get-HklmStrings 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration' $valueName)) {
            $major = Get-OfficeMajorFromVersion $value
            if ($major -gt 0) { return $major }
        }
    }
    0
}

function Test-OfficeHostInstalled($OfficeHost) {
    foreach ($version in $SupportedVersions) {
        foreach ($candidate in Get-KnownOfficeExePaths $version $OfficeHost.Exe) {
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $true }
        }
        foreach ($candidate in Get-InstallRootExeCandidates $version $OfficeHost) {
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $true }
        }
    }

    foreach ($appPath in Get-AppPathCandidates $OfficeHost) {
        if (-not (Test-Path -LiteralPath $appPath -PathType Leaf)) { continue }
        $major = Get-OfficeMajorFromPath $appPath
        if ($major -ge 15) { return $true }
        if ($major -eq 0) {
            # Custom install folder: version it from Click-to-Run data,
            # exactly like the installer; never guess from the folder name.
            if ((Get-ClickToRunMajor) -ge 15) { return $true }
        }
        # $major 1..14: an older Office owns this App Path; it is not
        # supported evidence and must not be overridden by C2R data.
    }
    $false
}

function Resolve-InstallDir([string]$Dir) {
    # Callers may pass a RELATIVE InstallDir (the hosted-runner audit in
    # build.yml passes .\installer\payload). System.Uri refuses a relative
    # path ("Invalid URI: The format of the URI could not be determined"),
    # which failed the audit for every host even with no Office installed
    # and no registration to repair. Absolutize once, up front: expand any
    # %VAR% form and resolve '.'/'..' against the current directory.
    # GetFullPath does not require the folder to exist, so -Remove and the
    # stale-registration check still derive the exact manifest URI the
    # installer wrote after the payload folder is gone. An empty InstallDir
    # is a caller error and fails closed with a clear message instead of a
    # cryptic URI exception per host.
    $trimmed = if ($null -eq $Dir) { '' } else { $Dir.Trim() }
    while ($trimmed.Length -ge 2 -and
           (($trimmed[0] -eq '"' -and $trimmed[$trimmed.Length - 1] -eq '"') -or
            ($trimmed[0] -eq "'" -and $trimmed[$trimmed.Length - 1] -eq "'"))) {
        $trimmed = $trimmed.Substring(1, $trimmed.Length - 2).Trim()
    }
    if ([string]::IsNullOrWhiteSpace($trimmed)) {
        throw 'InstallDir is empty; pass the OMNIX installation directory.'
    }
    $expanded = [Environment]::ExpandEnvironmentVariables($trimmed)
    if ($expanded -match '(^|[\\/])%[^%\\/]+%') {
        # ExpandEnvironmentVariables leaves an undefined %VAR% literal;
        # GetFullPath would silently turn it into a folder of that name
        # under the current directory, and -Remove would then derive a
        # manifest URI for an installation that does not exist and pass
        # having removed nothing. Fail closed instead.
        throw "InstallDir contains an undefined environment variable: $trimmed"
    }
    [IO.Path]::GetFullPath($expanded)
}

function Resolve-OutputPath([string]$Path) {
    # Same input class as InstallDir: the hosted-runner audit passes a
    # relative OutputPath, a manual caller may pass a quoted or %VAR%
    # form. Absolutize so the report lands where the caller named it,
    # not wherever this process's current directory happens to be.
    $trimmed = if ($null -eq $Path) { '' } else { $Path.Trim().Trim('"').Trim() }
    if ([string]::IsNullOrWhiteSpace($trimmed)) {
        throw 'OutputPath is empty; pass the maintenance report path.'
    }
    $expanded = [Environment]::ExpandEnvironmentVariables($trimmed)
    if ($expanded -match '(^|[\\/])%[^%\\/]+%') {
        throw "OutputPath contains an undefined environment variable: $trimmed"
    }
    [IO.Path]::GetFullPath($expanded)
}

function Get-ManifestUriValue([string]$HostName) {
    # GetFullPath again here (a no-op on the already-resolved InstallDir)
    # so this function can never hand System.Uri a relative path, whatever
    # a future caller or refactor does to $InstallDir.
    $path = [IO.Path]::GetFullPath((Join-Path $InstallDir ("OMNIX.$HostName.vsto")))
    $uri = New-Object System.Uri -ArgumentList $path
    ($uri.AbsoluteUri + '|vstolocal')
}

function Get-ManifestUri([string]$HostName) {
    $path = Join-Path $InstallDir ("OMNIX.$HostName.vsto")
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required VSTO deployment manifest is missing: OMNIX.$HostName.vsto"
    }
    Get-ManifestUriValue $HostName
}

function Test-ManifestMatches([string]$Actual, [string]$Expected) {
    # The installer percent-encodes only %, space and #; System.Uri (used to
    # build the expected value) also UTF-8-encodes non-ASCII profile folders.
    # Compare unescaped equivalence so such an install is recognised as
    # correct instead of being rewritten on every logon scan (which would
    # also strand the key at uninstall, whose expected form is the
    # installer's). A genuinely different path still compares unequal.
    if ([string]::IsNullOrEmpty($Actual)) { return $false }
    if ([string]::Equals($Actual, $Expected, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    try {
        return [string]::Equals(
            [Uri]::UnescapeDataString($Actual),
            [Uri]::UnescapeDataString($Expected),
            [StringComparison]::OrdinalIgnoreCase)
    } catch { return $false }
}

function Get-CanonicalRegistrationPath([string]$HostName) {
    "HKCU:\Software\Microsoft\Office\$HostName\Addins\OMNIX"
}

function Get-AddinsRootPath([string]$HostName) {
    "HKCU:\Software\Microsoft\Office\$HostName\Addins"
}

function Get-AddinsRootPaths([string]$HostName) {
    # Every per-user Addins root an OMNIX-shaped key can hide in: the
    # canonical versionless root, the legacy versioned roots an early
    # build wrote, and the WOW6432Node root some 32-bit installers write
    # under HKCU even though Office reads the shared HKCU\Software key.
    # Enumerating only the canonical root left legacy/WOW duplicates
    # behind forever (stale cleanup reported success while the key
    # survived), so duplicate/stale/remove all walk this full list.
    @(
        "HKCU:\Software\Microsoft\Office\$HostName\Addins",
        "HKCU:\Software\Microsoft\Office\16.0\$HostName\Addins",
        "HKCU:\Software\Microsoft\Office\15.0\$HostName\Addins",
        "HKCU:\Software\WOW6432Node\Microsoft\Office\$HostName\Addins"
    )
}

function Get-LegacyRegistrationPaths([string]$HostName) {
    @(
        "HKCU:\Software\Microsoft\Office\16.0\$HostName\Addins\OMNIX",
        "HKCU:\Software\Microsoft\Office\15.0\$HostName\Addins\OMNIX"
    )
}

function Get-RegistrationValues([string]$Path) {
    $values = [pscustomobject]@{ LoadBehavior=$null; Manifest=$null; FriendlyName=$null; Description=$null }
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return $values }
    $item = Get-ItemProperty -LiteralPath $Path -ErrorAction SilentlyContinue
    # StrictMode: reading a missing registry value as a property throws, which
    # would turn a partially-written key into a permanent audit failure that
    # the repair path never reaches. Read through PSObject.Properties.
    if ($null -ne $item) {
        foreach ($name in @('LoadBehavior','Manifest','FriendlyName','Description')) {
            if ($null -ne $item.PSObject.Properties[$name]) { $values.$name = $item.$name }
        }
    }
    $values
}

function Test-OwnedRegistrationKey([string]$Path, [string]$HostName, [string]$ExpectedManifest) {
    # One ownership predicate, identical in the installer duplicate
    # check and post-install-verify: ours when the manifest is this
    # installation's, OR the manifest references this host's
    # OMNIX.<Host>.vsto anywhere (VSTOInstaller ClickOnce cache, a
    # development build's bin folder -- the shape the VSTO build itself
    # registers on a CI runner), OR the exact FriendlyName/Description
    # pair the host projects ship is present. Requiring pair AND
    # manifest together (the old form) stranded partial keys: a
    # pair-only key whose Manifest value was lost, and a manifest-only
    # key whose pair was never written, survived every stale/remove
    # pass. A foreign add-in (different name shape, pair and manifest)
    # is still preserved: callers only ever pass OMNIX-named keys.
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return $false }
    $values = Get-RegistrationValues $Path
    $manifest = [string]$values.Manifest
    if (Test-ManifestMatches $manifest $ExpectedManifest) { return $true }
    if ($manifest.IndexOf("OMNIX.$HostName.vsto", [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true }
    if ([string]::Equals([string]$values.FriendlyName, 'OMNIX', [StringComparison]::OrdinalIgnoreCase) -and
        [string]::Equals([string]$values.Description, 'OMNIX AI Office', [StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }
    $false
}

function Get-OwnedLegacyRegistrationPaths([string]$HostName, [string]$ExpectedManifest) {
    @(Get-LegacyRegistrationPaths $HostName | Where-Object {
        Test-OwnedRegistrationKey $_ $HostName $ExpectedManifest
    })
}

function Get-OwnedDuplicateRegistrationPaths([string]$HostName, [string]$ExpectedManifest) {
    # Dual-deployment duplicates: VSTOInstaller /Install and the VSTO
    # build itself create their own Addins subkey (typically
    # OMNIX.<Host>, the assembly-name add-in ID) beside the canonical
    # OMNIX key. Left in place, Office loads the add-in twice. Every
    # per-user Addins root is walked (canonical, legacy 16.0/15.0,
    # WOW6432Node): a duplicate under a legacy root is the same stale
    # registration as one under the canonical root. The canonical and
    # legacy OMNIX keys themselves are counted by their own paths, not
    # here; a WOW6432Node OMNIX key has no other owner path, so it is
    # collected here.
    $canonicalRoot = Get-AddinsRootPath $HostName
    $legacyRoots = @(
        "HKCU:\Software\Microsoft\Office\16.0\$HostName\Addins",
        "HKCU:\Software\Microsoft\Office\15.0\$HostName\Addins"
    )
    $paths = @()
    foreach ($root in Get-AddinsRootPaths $HostName) {
        if (-not (Test-Path -LiteralPath $root -PathType Container)) { continue }
        foreach ($child in @(Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
            $name = [string]$child.PSChildName
            if (-not $name.StartsWith('OMNIX', [StringComparison]::OrdinalIgnoreCase)) { continue }
            if ([string]::Equals($name, 'OMNIX', [StringComparison]::OrdinalIgnoreCase) -and
                ($root -eq $canonicalRoot -or $legacyRoots -contains $root)) { continue }
            $path = Join-Path $root $name
            if (Test-OwnedRegistrationKey $path $HostName $ExpectedManifest) { $paths += $path }
        }
    }
    $paths
}

function Get-MachineRegistrationKeyCount([string]$HostName, [string]$ExpectedManifest) {
    # All-users (HKLM) OMNIX registration, both registry views (the
    # 64-bit view and the WOW6432Node 32-bit view Microsoft documents
    # for all-users VSTO deployment), canonical and legacy roots. This
    # per-user script never writes HKLM and must not delete from it
    # (limited logon task, no elevation); but silently passing while
    # Office also loads an HKLM OMNIX key would hide a double-load /
    # stale all-users deployment, so it is counted and reported as a
    # failure an administrator must remove. OMNIX is a manifest-based
    # VSTO add-in: there is no ProgID/CLSID/InprocServer32 COM
    # registration to clean in any hive.
    $count = 0
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64,[Microsoft.Win32.RegistryView]::Registry32)) {
        $base = $null
        try {
            $base = Open-Hklm $view
            foreach ($rootPath in @(
                "SOFTWARE\Microsoft\Office\$HostName\Addins",
                "SOFTWARE\Microsoft\Office\16.0\$HostName\Addins",
                "SOFTWARE\Microsoft\Office\15.0\$HostName\Addins")) {
                $root = $null
                try {
                    $root = $base.OpenSubKey($rootPath, $false)
                    if ($null -eq $root) { continue }
                    foreach ($name in @($root.GetSubKeyNames())) {
                        if (-not $name.StartsWith('OMNIX', [StringComparison]::OrdinalIgnoreCase)) { continue }
                        $child = $null
                        try {
                            $child = $root.OpenSubKey($name, $false)
                            if ($null -eq $child) { continue }
                            $manifest = [string]$child.GetValue('Manifest', $null)
                            $owned = (Test-ManifestMatches $manifest $ExpectedManifest) -or
                                ($manifest.IndexOf("OMNIX.$HostName.vsto", [StringComparison]::OrdinalIgnoreCase) -ge 0) -or
                                ([string]::Equals([string]$child.GetValue('FriendlyName', $null), 'OMNIX', [StringComparison]::OrdinalIgnoreCase) -and
                                 [string]::Equals([string]$child.GetValue('Description', $null), 'OMNIX AI Office', [StringComparison]::OrdinalIgnoreCase))
                            if ($owned) { $count++ }
                        } catch { }
                        finally { if ($null -ne $child) { $child.Dispose() } }
                    }
                } catch { }
                finally { if ($null -ne $root) { $root.Dispose() } }
            }
        } catch { }
        finally { if ($null -ne $base) { $base.Dispose() } }
    }
    $count
}

function Remove-RegistrationPaths([string[]]$Paths) {
    $removed = 0
    foreach ($path in $Paths) {
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Recurse -Force
            $removed++
        }
    }
    $removed
}

function Get-RegistrationState([string]$HostName, [string]$ExpectedManifest) {
    $path = Get-CanonicalRegistrationPath $HostName
    $legacyCount = @(Get-OwnedLegacyRegistrationPaths $HostName $ExpectedManifest).Count
    $duplicateCount = @(Get-OwnedDuplicateRegistrationPaths $HostName $ExpectedManifest).Count
    if (-not (Test-Path -LiteralPath $path -PathType Container)) {
        return [pscustomobject]@{
            Exists=$false; Correct=$false; LoadBehavior=$null; Manifest=$null; Path=$path
            LegacyCount=$legacyCount; DuplicateCount=$duplicateCount
        }
    }
    $values = Get-RegistrationValues $path
    # Correct means the full registration the installer writes -- not just
    # LoadBehavior/Manifest -- and no legacy or duplicate OMNIX key beside
    # it. Anything less is repaired (or fails audit) instead of passing.
    $correct = ($values.LoadBehavior -eq 3 -and
        (Test-ManifestMatches ([string]$values.Manifest) $ExpectedManifest) -and
        [string]::Equals([string]$values.FriendlyName, 'OMNIX', [StringComparison]::OrdinalIgnoreCase) -and
        [string]::Equals([string]$values.Description, 'OMNIX AI Office', [StringComparison]::OrdinalIgnoreCase) -and
        $legacyCount -eq 0 -and $duplicateCount -eq 0)
    [pscustomobject]@{
        Exists=$true; Correct=$correct; LoadBehavior=$values.LoadBehavior
        Manifest=[string]$values.Manifest; Path=$path
        LegacyCount=$legacyCount; DuplicateCount=$duplicateCount
    }
}

function Ensure-Registration([string]$HostName, [string]$Manifest) {
    $path = Get-CanonicalRegistrationPath $HostName
    New-Item -Path $path -Force | Out-Null
    # LoadBehavior=3 LAST (mirrors RegisterHost in installer.iss):
    # Microsoft documents that a load error flips LoadBehavior 3 -> 2
    # where it stays, so arming auto-load before the Manifest value is
    # correct lets an Office start during this repair (logon race)
    # fail the load and leave the repaired registration disabled.
    New-ItemProperty -LiteralPath $path -Name 'Manifest' -Value $Manifest -PropertyType String -Force | Out-Null
    New-ItemProperty -LiteralPath $path -Name 'Description' -Value 'OMNIX AI Office' -PropertyType String -Force | Out-Null
    New-ItemProperty -LiteralPath $path -Name 'FriendlyName' -Value 'OMNIX' -PropertyType String -Force | Out-Null
    New-ItemProperty -LiteralPath $path -Name 'LoadBehavior' -Value 3 -PropertyType DWord -Force | Out-Null
}

function Remove-OmnixRegistration([string]$HostName, [string]$ExpectedManifest) {
    # Only keys owned by this installation (see Test-OwnedRegistrationKey);
    # returns how many keys were actually removed.
    $removed = 0
    $canonical = Get-CanonicalRegistrationPath $HostName
    if (Test-OwnedRegistrationKey $canonical $HostName $ExpectedManifest) {
        $removed += Remove-RegistrationPaths @($canonical)
    }
    $removed += Remove-RegistrationPaths @(Get-OwnedLegacyRegistrationPaths $HostName $ExpectedManifest)
    $removed += Remove-RegistrationPaths @(Get-OwnedDuplicateRegistrationPaths $HostName $ExpectedManifest)
    $removed
}

function Get-OwnedRegistrationKeyCount([string]$HostName, [string]$ExpectedManifest) {
    $count = @(Get-OwnedLegacyRegistrationPaths $HostName $ExpectedManifest).Count
    $count += @(Get-OwnedDuplicateRegistrationPaths $HostName $ExpectedManifest).Count
    if (Test-OwnedRegistrationKey (Get-CanonicalRegistrationPath $HostName) $HostName $ExpectedManifest) { $count++ }
    $count
}

$report = [ordered]@{
    TestId = 'OFFICE-REGISTRATION-MAINTENANCE-002'
    EvidenceSchema = 5
    TimestampUtc = [DateTime]::UtcNow.ToString('o')
    AuditOnly = [bool]$AuditOnly
    Remove = [bool]$Remove
    RequireInstalledHost = [bool]$RequireInstalledHost
    RegistrationPathModel = 'HKCU\Software\Microsoft\Office\<Host>\Addins\OMNIX'
    InstalledHostCount = 0
    UniqueInstalledHostCount = 0
    CorrectBeforeCount = 0
    RepairedCount = 0
    CorrectAfterCount = 0
    RemovedCount = 0
    DuplicateRemovedCount = 0
    StaleRemovedCount = 0
    MachineRegistrationCount = 0
    Failures = @()
    Results = @()
    Safety = 'Executable-backed detection mirroring the installer; versionless Microsoft-documented VSTO Addins path; per-user OMNIX-owned keys only (canonical, legacy and duplicate under every HKCU Addins root incl. WOW6432Node); HKLM all-users OMNIX keys audited in both registry views and reported, never deleted by this limited per-user task; no Office Resiliency/Trust Center/document/network/provider-secret changes.'
    OverallPass = $false
}

$failures = @()
$rows = @()

try {
    if ([string]::IsNullOrWhiteSpace($InstallDir)) {
        if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
            throw 'LOCALAPPDATA is not set and no -InstallDir was given; refusing to guess a root-relative install folder.'
        }
        $InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\OMNIX'
    }
    $InstallDir = Resolve-InstallDir $InstallDir
    if (-not $Remove -and -not (Test-Path -LiteralPath (Join-Path $InstallDir 'OMNIX.Core.dll') -PathType Leaf)) {
        throw 'OMNIX.Core.dll is missing from the configured installation directory.'
    }

    foreach ($officeHost in $Hosts) {
        # HKLM audit runs in every mode (audit, repair, stale, remove):
        # an all-users OMNIX key loads beside / instead of the per-user
        # one and no per-user pass can remove it, so it must surface as
        # a named failure instead of a silent pass.
        try {
            $machineCount = Get-MachineRegistrationKeyCount $officeHost.Name (Get-ManifestUriValue $officeHost.Name)
            $report.MachineRegistrationCount += $machineCount
            if ($machineCount -gt 0) {
                $failures += "$($officeHost.Name) has $machineCount all-users (HKLM) OMNIX registration key(s); per-user maintenance cannot remove HKLM keys -- an administrator must remove the all-users deployment."
            }
        } catch {
            $failures += "$($officeHost.Name): HKLM registration audit failed: $($_.Exception.Message)"
        }
        if ($Remove) {
            try {
                $expectedManifest = Get-ManifestUriValue $officeHost.Name
                $removed = Remove-OmnixRegistration $officeHost.Name $expectedManifest
                $report.RemovedCount += $removed
                $rows += [pscustomobject]@{
                    Host=$officeHost.Name; Installed=$null; CorrectBefore=$null
                    Changed=[bool]($removed -gt 0); RemovedKeyCount=$removed
                    CorrectAfter=$null; Pass=$true
                }
            } catch {
                $failures += "$($officeHost.Name): removal failed: $($_.Exception.Message)"
            }
            continue
        }

        $installed = Test-OfficeHostInstalled $officeHost
        if (-not $installed) {
            # No supported host: a registration owned by this installation
            # is stale (Office uninstalled or replaced by a pre-2013
            # version) and must not stay live for a later older Office.
            try {
                $expectedManifest = Get-ManifestUriValue $officeHost.Name
                $staleCount = Get-OwnedRegistrationKeyCount $officeHost.Name $expectedManifest
                $changed = $false
                $pass = ($staleCount -eq 0)
                if (-not $AuditOnly -and $staleCount -gt 0) {
                    $removed = Remove-OmnixRegistration $officeHost.Name $expectedManifest
                    $report.StaleRemovedCount += $removed
                    $report.RemovedCount += $removed
                    $changed = ($removed -gt 0)
                    $pass = ((Get-OwnedRegistrationKeyCount $officeHost.Name $expectedManifest) -eq 0)
                }
                if (-not $pass) {
                    $failures += "$($officeHost.Name) has stale OMNIX registration but no supported Office host was detected."
                }
                if ($staleCount -gt 0 -or $changed) {
                    $rows += [pscustomobject]@{
                        Host=$officeHost.Name; Installed=$false; StaleKeyCount=$staleCount
                        CorrectBefore=[bool]($staleCount -eq 0); Changed=[bool]$changed
                        CorrectAfter=[bool]$pass; Pass=[bool]$pass
                    }
                }
            } catch {
                $failures += "$($officeHost.Name): $($_.Exception.Message)"
            }
            continue
        }
        $report.InstalledHostCount++

        try {
            $manifest = Get-ManifestUri $officeHost.Name
            $before = Get-RegistrationState $officeHost.Name $manifest
            if ($before.Correct) { $report.CorrectBeforeCount++ }
            $changed = $false

            if (-not $AuditOnly -and -not $before.Correct) {
                $removedLegacy = Remove-RegistrationPaths @(Get-OwnedLegacyRegistrationPaths $officeHost.Name $manifest)
                $removedDuplicates = Remove-RegistrationPaths @(Get-OwnedDuplicateRegistrationPaths $officeHost.Name $manifest)
                $report.DuplicateRemovedCount += $removedDuplicates
                $report.RemovedCount += ($removedLegacy + $removedDuplicates)
                Ensure-Registration $officeHost.Name $manifest
                $changed = $true
                $report.RepairedCount++
            }

            $after = Get-RegistrationState $officeHost.Name $manifest
            $pass = if ($AuditOnly) { [bool]$before.Correct } else { [bool]$after.Correct }
            if ($after.Correct) { $report.CorrectAfterCount++ }
            if (-not $pass) { $failures += "$($officeHost.Name) OMNIX registration is not correct at $($after.Path)." }

            $rows += [pscustomobject]@{
                Host=$officeHost.Name
                Installed=$true
                RegistrationPath=$after.Path
                CorrectBefore=[bool]$before.Correct
                Changed=[bool]$changed
                CorrectAfter=[bool]$after.Correct
                LegacyKeyCount=[int]$after.LegacyCount
                DuplicateKeyCount=[int]$after.DuplicateCount
                Pass=[bool]$pass
            }
        }
        catch {
            $failures += "$($officeHost.Name): $($_.Exception.Message)"
            $rows += [pscustomobject]@{ Host=$officeHost.Name; Installed=$true; CorrectBefore=$false; Changed=$false; CorrectAfter=$false; Pass=$false }
        }
    }

    $report.UniqueInstalledHostCount = $report.InstalledHostCount
    if ($RequireInstalledHost -and -not $Remove -and $report.InstalledHostCount -eq 0) {
        $failures += 'No supported Excel, Word or PowerPoint host was detected (RequireInstalledHost).'
    }
}
catch {
    $failures += $_.Exception.Message
}

$report.Results = $rows
$report.Failures = $failures
$report.OverallPass = ($failures.Count -eq 0)

try {
    # Default report path resolved here, not in the param default (see
    # param block): with LOCALAPPDATA unset there is no safe default, so
    # skip the file report instead of writing \OMNIX\logs at the drive
    # root. The scan/removal above and the exit code are unaffected.
    if ([string]::IsNullOrWhiteSpace($OutputPath)) {
        if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
            throw 'LOCALAPPDATA is not set and no -OutputPath was given; skipping the file report.'
        }
        $OutputPath = Join-Path $env:LOCALAPPDATA 'OMNIX\logs\office-registration-maintenance.json'
    }
    $resolvedOutput = Resolve-OutputPath $OutputPath
    $dir = Split-Path -Parent $resolvedOutput
    # CreateDirectory, not New-Item -Path: -Path wildcard-expands, so a
    # profile folder containing [ ] would create the wrong directory.
    if ($dir) { [void][IO.Directory]::CreateDirectory($dir) }
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $resolvedOutput -Encoding UTF8
} catch { }

if (-not $Quiet) { $report | ConvertTo-Json -Depth 8 }
if (-not $report.OverallPass) { exit 1 }
exit 0
