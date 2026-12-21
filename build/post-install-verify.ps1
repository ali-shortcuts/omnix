# ============================================================================
# post-install-verify.ps1
# OMNIX v0.1: verify installed payload identity, the exact registration
# shape at HKCU\Software\Microsoft\Office\<Host>\Addins\OMNIX (values, no
# legacy versioned key, no duplicate OMNIX Addins key), and that every
# registered host actually connects in Office.
#
# Exit codes (the installer maps these; keep them stable):
#   0  payload, registration shape and automatic connect all pass
#   20 no canonical OMNIX registration for any host
#   21 a registered host did not automatically connect in Office
#      (with a failed Microsoft deployment step this is trust-pending,
#      not a failed install -- see installer.iss GetCustomSetupExitCode)
#   22 installed payload identity verification failed
#   24 registration shape is wrong (values, legacy or duplicate keys)
# ============================================================================

$ErrorActionPreference = 'Stop'
# Absolutize the install folder before anything derives a path or a
# System.Uri from it: invoked as .\post-install-verify.ps1 the script
# path (and therefore $installDir) is relative, and System.Uri refuses
# a relative manifest path with "Invalid URI" -- the same class that
# failed the hosted-runner registration audit. $PSScriptRoot is the
# fallback when MyCommand.Path is empty (dot-sourced/interactive).
$scriptPath = $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($scriptPath)) { $scriptPath = Join-Path $PSScriptRoot 'post-install-verify.ps1' }
$installDir = [IO.Path]::GetFullPath((Split-Path -Parent $scriptPath))
$logDir = if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
    Join-Path $installDir 'logs'
} else {
    Join-Path $env:LOCALAPPDATA 'OMNIX\logs'
}
[void][IO.Directory]::CreateDirectory($logDir)
$log = Join-Path $logDir 'post-install-verify.log'

function Log([string]$msg) {
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  $msg"
    Add-Content -Path $log -Value $line
    Write-Host $line
    # Bug monitor: structured install event, merged/redacted by OMNIX export.
    try {
        $severity = if ($msg -match 'FATAL') { 'fatal' }
            elseif ($msg -match 'FAIL|ERROR') { 'error' }
            elseif ($msg -match 'WARN|HINT|DIAGNOSTIC') { 'warning' } else { 'info' }
        $safe = $msg
        if (-not [string]::IsNullOrEmpty($env:LOCALAPPDATA)) { $safe = $safe.Replace($env:LOCALAPPDATA, '%LOCALAPPDATA%') }
        if (-not [string]::IsNullOrEmpty($env:USERPROFILE)) { $safe = $safe.Replace($env:USERPROFILE, '%USERPROFILE%') }
        $event = [ordered]@{
            tsUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
            severity = $severity; category = 'install'
            operation = 'post_install_verify'; host = ''; message = $safe
        }
        Add-Content -Path (Join-Path $logDir 'install-events.jsonl') `
            -Value ($event | ConvertTo-Json -Compress)
    } catch {}
}

function File-Hash([string]$path) {
    # SHA256 via .NET only: the installer helper environment does not guarantee
    # module cmdlet autoload (Get-FileHash was not recognized there, exit 1).
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    $stream = $null; $sha = $null
    try {
        $stream = [System.IO.File]::OpenRead($path)
        $sha = [System.Security.Cryptography.SHA256]::Create()
        $bytes = $sha.ComputeHash($stream)
        return ([System.BitConverter]::ToString($bytes)).Replace('-', '').ToLowerInvariant()
    }
    catch { Log "WARN [PayloadIdentity]: could not hash ${path}: $($_.Exception.Message)"; return $null }
    finally {
        if ($null -ne $sha) { $sha.Dispose() }
        if ($null -ne $stream) { $stream.Dispose() }
    }
}

function Verify-BuildIdentity {
    $identityPath = Join-Path $installDir 'OMNIX-build-identity.json'
    if (-not (Test-Path -LiteralPath $identityPath -PathType Leaf)) {
        Log "FAIL [PayloadIdentity]: missing $identityPath"
        return $false
    }
    try { $identity = Get-Content -LiteralPath $identityPath -Raw | ConvertFrom-Json }
    catch { Log "FAIL [PayloadIdentity]: invalid JSON: $($_.Exception.Message)"; return $false }

    if ($identity.TestId -ne 'OMNIX-BUILD-IDENTITY-001' -or [int]$identity.EvidenceSchema -lt 1) {
        Log 'FAIL [PayloadIdentity]: unexpected TestId/schema.'
        return $false
    }
    if ([string]$identity.SourceCommit -notmatch '^[0-9a-fA-F]{40}$') {
        Log 'FAIL [PayloadIdentity]: invalid SourceCommit.'
        return $false
    }

    $expected = [ordered]@{
        'OMNIX.Core.dll' = [string]$identity.CoreSha256
        'OMNIX.Excel.dll' = [string]$identity.ExcelSha256
        'OMNIX.Word.dll' = [string]$identity.WordSha256
        'OMNIX.PowerPoint.dll' = [string]$identity.PowerPointSha256
    }
    foreach ($entry in $expected.GetEnumerator()) {
        if ($entry.Value -notmatch '^[0-9a-fA-F]{64}$') { Log "FAIL [PayloadIdentity]: invalid expected hash for $($entry.Key)."; return $false }
        $actual = File-Hash (Join-Path $installDir $entry.Key)
        if ([string]::IsNullOrWhiteSpace($actual) -or $actual -ne $entry.Value.ToLowerInvariant()) {
            Log "FAIL [PayloadIdentity]: hash mismatch for $($entry.Key)."
            return $false
        }
    }
    Log "PASS [PayloadIdentity]: source=$([string]$identity.SourceCommit) identity_sha256=$(File-Hash $identityPath)"
    return $true
}

function Get-OmnixRegistrationPath([string]$hostName) { "HKCU:\Software\Microsoft\Office\$hostName\Addins\OMNIX" }
function Test-OmnixRegistration([string]$hostName) { Test-Path -LiteralPath (Get-OmnixRegistrationPath $hostName) }

function Get-RegistrationValue([string]$path, [string]$name) {
    $item = Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue
    if ($null -eq $item -or $null -eq $item.PSObject.Properties[$name]) { return $null }
    $item.$name
}

function Test-RegistrationShape([string]$hostName) {
    # Exactly one OMNIX registration per host, with the values the
    # installer writes. A legacy versioned key or a duplicate OMNIX.*
    # key (the shape Microsoft VSTOInstaller deployment leaves) means
    # Office would load the add-in twice; that is a shape failure (24),
    # never something to mask as trust-pending.
    $problems = @()
    $canonical = Get-OmnixRegistrationPath $hostName
    if (Test-Path -LiteralPath $canonical -PathType Container) {
        $manifestPath = [IO.Path]::GetFullPath((Join-Path $installDir ("OMNIX.$hostName.vsto")))
        $expectedManifest = ((New-Object System.Uri -ArgumentList $manifestPath).AbsoluteUri + '|vstolocal')
        $actualManifest = [string](Get-RegistrationValue $canonical 'Manifest')
        $manifestOk = [string]::Equals($actualManifest, $expectedManifest, [StringComparison]::OrdinalIgnoreCase)
        if (-not $manifestOk -and -not [string]::IsNullOrEmpty($actualManifest)) {
            try {
                $manifestOk = [string]::Equals(
                    [Uri]::UnescapeDataString($actualManifest),
                    [Uri]::UnescapeDataString($expectedManifest),
                    [StringComparison]::OrdinalIgnoreCase)
            } catch { $manifestOk = $false }
        }
        if (-not $manifestOk) { $problems += "Manifest='$actualManifest' does not point at this installation" }
        if ((Get-RegistrationValue $canonical 'LoadBehavior') -ne 3) { $problems += 'LoadBehavior is not 3' }
        if ([string](Get-RegistrationValue $canonical 'FriendlyName') -ne 'OMNIX') { $problems += 'FriendlyName is not OMNIX' }
        if ([string](Get-RegistrationValue $canonical 'Description') -ne 'OMNIX AI Office') { $problems += 'Description is not OMNIX AI Office' }
    }
    foreach ($version in @('16.0','15.0')) {
        $legacy = "HKCU:\Software\Microsoft\Office\$version\$hostName\Addins\OMNIX"
        if (Test-Path -LiteralPath $legacy) { $problems += "legacy versioned key exists: $legacy" }
    }
    $addinsRoot = "HKCU:\Software\Microsoft\Office\$hostName\Addins"
    if (Test-Path -LiteralPath $addinsRoot -PathType Container) {
        foreach ($child in @(Get-ChildItem -LiteralPath $addinsRoot -ErrorAction SilentlyContinue)) {
            $name = [string]$child.PSChildName
            if ($name -eq 'OMNIX' -or -not $name.StartsWith('OMNIX', [StringComparison]::OrdinalIgnoreCase)) { continue }
            $childPath = Join-Path $addinsRoot $name
            $childManifest = [string](Get-RegistrationValue $childPath 'Manifest')
            $owned = ($childManifest.IndexOf("OMNIX.$hostName.vsto", [StringComparison]::OrdinalIgnoreCase) -ge 0) -or
                ([string](Get-RegistrationValue $childPath 'FriendlyName') -eq 'OMNIX' -and
                 [string](Get-RegistrationValue $childPath 'Description') -eq 'OMNIX AI Office')
            if ($owned) { $problems += "duplicate OMNIX add-in key exists: $childPath" }
        }
    }
    if ($problems.Count -gt 0) {
        Log "FAIL [$hostName]: registration shape: $($problems -join '; ')"
        return $false
    }
    Log "PASS [$hostName]: registration shape (single canonical key, correct values, no legacy/duplicate keys)."
    return $true
}
function Release-ComObject($obj) { if ($null -ne $obj) { try { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($obj) } catch {} } }
function Get-ComAddIns($app) {
    $collection = $app.COMAddIns; $items = @()
    try { $count = [int]$collection.Count; for ($i = 1; $i -le $count; $i++) { try { $items += $collection.Item($i) } catch {} } } catch {}
    [pscustomobject]@{ Collection=$collection; Items=$items }
}

function Verify-Host([string]$hostName, [string]$progId) {
    if (-not (Test-OmnixRegistration $hostName)) { Log "SKIP [$hostName]: no canonical OMNIX VSTO registry registration exists."; return $true }
    $app = $null; $comAddIns = $null; $addinItems = @(); $found = $false; $connected = $false; $matchCount = 0; $matchedAddin = $null
    try {
        Log "START [$hostName]: creating $progId COM automation object..."
        $app = New-Object -ComObject $progId
        try { $app.Visible = $false } catch {}; try { $app.DisplayAlerts = $false } catch {}; try { Log "INFO [$hostName]: version=$($app.Version)" } catch {}
        $wrapped = Get-ComAddIns $app; $comAddIns = $wrapped.Collection; $addinItems = @($wrapped.Items)
        foreach ($addin in $addinItems) {
            try {
                $description = [string]$addin.Description; $addinProgId = [string]$addin.ProgId
                if (($description -like '*OMNIX*') -or ($addinProgId -like '*OMNIX*')) {
                    # Count every match: stopping at the first would hide a
                    # duplicate deployment loading OMNIX twice.
                    $matchCount++
                    if (-not $found) {
                        $found = $true; $connected = [bool]$addin.Connect; $matchedAddin = $addin
                    }
                    Log "FOUND [$hostName]: Description='$description' ProgId='$addinProgId' Connect=$([bool]$addin.Connect)"
                }
            } catch { Log "WARN [$hostName]: COMAddIns item inspection failed: $($_.Exception.Message)" }
        }
        if (-not $found) { Log "FAIL [$hostName]: canonical registry entry exists but Application.COMAddIns does not expose OMNIX."; Log "HINT [$hostName]: inspect VSTO runtime, deployment/application manifest trust, dependent DLLs, Office Disabled Items, and startup-debug.log."; return $false }
        if ($matchCount -gt 1) { Log "FAIL [$hostName]: OMNIX appears $matchCount times in Application.COMAddIns (duplicate deployment/registration)."; return $false }
        if (-not $connected) {
            Log "FAIL [$hostName]: OMNIX was found but was NOT automatically Connect=True at Office startup."
            Log "DIAGNOSTIC [$hostName]: attempting Connect=true only to capture the actual VSTO load result. This does NOT convert the automatic-load failure into PASS."
            try { $matchedAddin.Connect = $true; Log "DIAGNOSTIC [$hostName]: Connect after manual diagnostic request=$([bool]$matchedAddin.Connect)" }
            catch { Log "ERROR [$hostName]: Connect=true threw $($_.Exception.GetType().FullName): $($_.Exception.Message)"; if ($_.Exception.InnerException) { Log "ERROR [$hostName]: inner=$($_.Exception.InnerException.Message)" } }
            return $false
        }
        Log "PASS [$hostName]: OMNIX discovered and automatically connected."; return $true
    }
    catch { Log "FAIL [$hostName]: verification exception $($_.Exception.GetType().FullName): $($_.Exception.Message)"; return $false }
    finally {
        try { if ($null -ne $app) { $app.Quit() } } catch {}
        foreach ($addin in $addinItems) { Release-ComObject $addin }; Release-ComObject $comAddIns; Release-ComObject $app
        [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    }
}

Log '=== OMNIX post-install verification starting ==='
$payloadIdentityPass = Verify-BuildIdentity
if (-not $payloadIdentityPass) { Log 'FAIL: installed payload identity verification failed.'; exit 22 }

$shapeResults = @()
foreach ($hostName in @('Excel','Word','PowerPoint')) {
    $shapeResults += [pscustomobject]@{ Host=$hostName; Passed=(Test-RegistrationShape $hostName) }
}
$shapeFailed = @($shapeResults | Where-Object { -not $_.Passed })
if ($shapeFailed.Count -gt 0) {
    Log "FAIL: OMNIX registration shape verification failed for: $(($shapeFailed | ForEach-Object { $_.Host }) -join ', ')"
    exit 24
}

$results = @()
$results += [pscustomobject]@{ Host='Excel'; Passed=(Verify-Host 'Excel' 'Excel.Application') }
$results += [pscustomobject]@{ Host='Word'; Passed=(Verify-Host 'Word' 'Word.Application') }
$results += [pscustomobject]@{ Host='PowerPoint'; Passed=(Verify-Host 'PowerPoint' 'PowerPoint.Application') }
$registeredHosts = @($results | Where-Object { Test-OmnixRegistration $_.Host }); $failed = @($registeredHosts | Where-Object { -not $_.Passed })
Log "SUMMARY: payload_identity=$payloadIdentityPass registered_hosts=$($registeredHosts.Count) failed=$($failed.Count)"
foreach ($r in $registeredHosts) { Log ("SUMMARY [{0}]: {1}" -f $r.Host, $(if ($r.Passed) {'PASS'} else {'FAIL'})) }
Log '=== OMNIX post-install verification finished ==='
if ($registeredHosts.Count -eq 0) { Log 'FAIL: canonical OMNIX Office registration was not found for any host.'; exit 20 }
if ($failed.Count -gt 0) { exit 21 }
exit 0
