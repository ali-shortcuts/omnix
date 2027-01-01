# ============================================================================
# post-install-verify.ps1
# OMNIX v0.4: verify installed payload identity, the exact registration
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

param(
    # Expected hosts/version from the installer: a missing host
    # registration must fail, not pass because another host exists.
    [string]$HostNames = '',
    [string]$ExpectedVersion = ''
)
$ErrorActionPreference = 'Stop'
$expectedHosts = @($HostNames -split ',' | ForEach-Object { $_.Trim() } |
    Where-Object { $_ })
# Absolutize the install folder before anything derives a path or a
# System.Uri from it: invoked as .\post-install-verify.ps1 the script
# path (and therefore $installDir) is relative, and System.Uri refuses
# a relative manifest path with "Invalid URI" -- the same class that
# failed the hosted-runner registration audit. $PSScriptRoot is the
# fallback when MyCommand.Path is empty (dot-sourced/interactive).
$scriptPath = $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($scriptPath)) { $scriptPath = Join-Path $PSScriptRoot 'post-install-verify.ps1' }
$installDir = [IO.Path]::GetFullPath((Split-Path -Parent $scriptPath))
# Known folder first (matches src/installer), env fallback.
$knownLocalAppData = [Environment]::GetFolderPath('LocalApplicationData')
$logDir = if (-not [string]::IsNullOrWhiteSpace($knownLocalAppData) -and $knownLocalAppData -match '^[A-Za-z]:[\\/]|^\\\\') {
    Join-Path $knownLocalAppData 'OMNIX\logs'
} elseif ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA) -or
    $env:LOCALAPPDATA -notmatch '^[A-Za-z]:[\\/]|^\\\\') { # ui0837d27 fully-qualified env only
    Join-Path $installDir 'logs'
} else {
    Join-Path $env:LOCALAPPDATA 'OMNIX\logs'
}
[void][IO.Directory]::CreateDirectory($logDir)
$log = Join-Path $logDir 'post-install-verify.log'

function Log([string]$msg) {
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  $msg"
    # -Encoding UTF8: PS 5.1 Add-Content defaults to ASCII and
    # mangled non-ASCII paths/messages to '?' in the evidence log.
    Add-Content -LiteralPath $log -Value $line -Encoding UTF8
    Write-Host $line
    # Bug monitor: structured install event, merged/redacted by OMNIX export.
    try {
        # failed=0 in a SUMMARY line is success, not an error
        # (Ali bug file: SUMMARY ... failed=0 classified error).
        $classify = $msg -replace '(?i)(failed|errorCount|errors|error)=0\b', ''
        $severity = if ($classify -match 'FATAL') { 'fatal' }
            elseif ($classify -match 'FAIL|ERROR') { 'error' }
            elseif ($msg -match 'WARN|HINT|DIAGNOSTIC') { 'warning' } else { 'info' }
        $safe = $msg
        # Backslash AND URI forms: manifest values are file:///C:/Users/
        # <name>/... (percent-encoded), which a backslash Replace never
        # matched -- the username leaked into the sendable events file.
        foreach ($pair in @(@($env:LOCALAPPDATA,'%LOCALAPPDATA%'),
                            @($env:APPDATA,'%APPDATA%'),
                            @($env:USERPROFILE,'%USERPROFILE%'))) {
            if ([string]::IsNullOrEmpty($pair[0])) { continue }
            $safe = $safe.Replace($pair[0], $pair[1])
            $slash = $pair[0].Replace('\','/')
            $safe = $safe.Replace($slash, $pair[1])
            $safe = $safe.Replace([Uri]::EscapeUriString($slash), $pair[1])
        }
        if (-not [string]::IsNullOrEmpty($env:USERNAME)) {
            $safe = $safe.Replace('/' + $env:USERNAME + '/', '/%USERNAME%/')
            $safe = $safe.Replace('/' + [Uri]::EscapeDataString($env:USERNAME) + '/', '/%USERNAME%/')
        }
        $event = [ordered]@{
            tsUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
            severity = $severity; category = 'install'
            operation = 'post_install_verify'; host = ''; message = $safe
        }
        Add-Content -LiteralPath (Join-Path $logDir 'install-events.jsonl') `
            -Value ($event | ConvertTo-Json -Compress) -Encoding UTF8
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
    if ([bool]$identity.SourceDirty) {
        Log 'FAIL [PayloadIdentity]: SourceDirty=true payload is not release evidence.'
        return $false
    }
    if ($ExpectedVersion -and [string]$identity.Version -ne $ExpectedVersion) {
        Log "FAIL [PayloadIdentity]: identity Version '$($identity.Version)' != installer '$ExpectedVersion'."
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
    # Unreadable (ACL) is not absent: SilentlyContinue made a
    # duplicate key read as not-owned and shape verification
    # passed while it survived. The marker matches no ownership
    # evidence and is reported explicitly by the duplicate loops.
    try { $item = Get-ItemProperty -LiteralPath $path -ErrorAction Stop }
    catch { return "`0UNREADABLE" }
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
    if ($expectedHosts -contains $hostName -and
        -not (Test-Path -LiteralPath $canonical -PathType Container)) {
        $problems += 'canonical registration missing for expected host'
    }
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
        # Value KINDS too: REG_SZ "3" passes -eq 3 in PowerShell but
        # Office expects DWORD and may not load the add-in at all.
        try {
            $regKey = Get-Item -LiteralPath $canonical -ErrorAction Stop
            if ($regKey.GetValueKind('LoadBehavior') -ne 'DWord') { $problems += 'LoadBehavior is not a DWORD' }
            foreach ($stringName in @('Manifest','FriendlyName','Description')) {
                if ($regKey.GetValueKind($stringName) -ne 'String') { $problems += "$stringName is not a string value" }
            }
        } catch { $problems += 'registration value kinds could not be read' }
        if ([string](Get-RegistrationValue $canonical 'FriendlyName') -ne 'OMNIX') { $problems += 'FriendlyName is not OMNIX' }
        if ([string](Get-RegistrationValue $canonical 'Description') -ne 'OMNIX AI Office') { $problems += 'Description is not OMNIX AI Office' }
    }
    foreach ($version in @('16.0','15.0')) {
        $legacy = "HKCU:\Software\Microsoft\Office\$version\$hostName\Addins\OMNIX"
        if (Test-Path -LiteralPath $legacy) { $problems += "legacy versioned key exists: $legacy" }
    }
    # Duplicate sweep over EVERY per-user Addins root (canonical, legacy
    # 16.0/15.0, WOW6432Node residue), mirroring maintenance/installer:
    # checking only the canonical root passed verification while a
    # legacy/WOW duplicate survived. The WOW6432Node OMNIX key itself
    # is a duplicate (no other owner path); canonical/legacy OMNIX are
    # judged above. One ownership predicate everywhere: manifest
    # references OMNIX.<Host>.vsto OR the exact shipped pair.
    foreach ($addinsRoot in @(
        "HKCU:\Software\Microsoft\Office\$hostName\Addins",
        "HKCU:\Software\Microsoft\Office\16.0\$hostName\Addins",
        "HKCU:\Software\Microsoft\Office\15.0\$hostName\Addins",
        "HKCU:\Software\WOW6432Node\Microsoft\Office\$hostName\Addins")) {
        # Test-Path reads an ACL-denied root as absent and shape
        # verification passed while a duplicate survived unread.
        try { $null = Get-Item -LiteralPath $addinsRoot -ErrorAction Stop }
        catch {
            if ($_.CategoryInfo.Category -ne 'ObjectNotFound') {
                $problems += "add-in key enumeration failed: $addinsRoot"
            }
            continue
        }
        # Enumeration error on an existing root is not absence:
        # SilentlyContinue passed shape verification while a
        # duplicate survived unread.
        try { $children = @(Get-ChildItem -LiteralPath $addinsRoot -ErrorAction Stop) }
        catch { $problems += "add-in key enumeration failed: $addinsRoot"; continue }
        foreach ($child in $children) {
            $name = [string]$child.PSChildName
            if (-not $name.StartsWith('OMNIX', [StringComparison]::OrdinalIgnoreCase)) { continue }
            if ($name -eq 'OMNIX' -and $addinsRoot -notlike '*WOW6432Node*') { continue }
            $childPath = Join-Path $addinsRoot $name
            $childManifest = [string](Get-RegistrationValue $childPath 'Manifest')
            $childFriendly = [string](Get-RegistrationValue $childPath 'FriendlyName')
            $childDescription = [string](Get-RegistrationValue $childPath 'Description')
            if ($childManifest -eq "`0UNREADABLE" -or $childFriendly -eq "`0UNREADABLE" -or $childDescription -eq "`0UNREADABLE") {
                $problems += "duplicate OMNIX add-in key values could not be read: $childPath"
                continue
            }
            # Pair-only only when Manifest is absent/empty: pair
            # + another copy's manifest is that copy's key.
            $owned = ($childManifest.IndexOf("OMNIX.$hostName.vsto", [StringComparison]::OrdinalIgnoreCase) -ge 0) -or
                ([string]::IsNullOrWhiteSpace($childManifest) -and
                 $childFriendly -eq 'OMNIX' -and $childDescription -eq 'OMNIX AI Office')
            if ($owned) { $problems += "duplicate OMNIX add-in key exists: $childPath" }
        }
    }
    # All-users (HKLM) OMNIX registration in either registry view loads
    # beside the per-user key (double tab/pane) and this per-user
    # install cannot remove it: shape failure naming the administrator
    # remedy, never a silent pass. Reported via the PSDrive view paths
    # (HKLM:\SOFTWARE is the 64-bit view, WOW6432Node the 32-bit view).
    foreach ($machineRoot in @(
        "HKLM:\SOFTWARE\Microsoft\Office\$hostName\Addins",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Office\$hostName\Addins",
        "HKLM:\SOFTWARE\Microsoft\Office\16.0\$hostName\Addins",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Office\16.0\$hostName\Addins",
        "HKLM:\SOFTWARE\Microsoft\Office\15.0\$hostName\Addins",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Office\15.0\$hostName\Addins")) {
        # Test-Path reads an ACL-denied root as absent and shape
        # verification passed while a duplicate survived unread.
        try { $null = Get-Item -LiteralPath $machineRoot -ErrorAction Stop }
        catch {
            if ($_.CategoryInfo.Category -ne 'ObjectNotFound') {
                $problems += "all-users add-in key enumeration failed: $machineRoot"
            }
            continue
        }
        try { $children = @(Get-ChildItem -LiteralPath $machineRoot -ErrorAction Stop) }
        catch { $problems += "all-users add-in key enumeration failed: $machineRoot"; continue }
        foreach ($child in $children) {
            $name = [string]$child.PSChildName
            if (-not $name.StartsWith('OMNIX', [StringComparison]::OrdinalIgnoreCase)) { continue }
            $childPath = Join-Path $machineRoot $name
            $childManifest = [string](Get-RegistrationValue $childPath 'Manifest')
            $childFriendly = [string](Get-RegistrationValue $childPath 'FriendlyName')
            $childDescription = [string](Get-RegistrationValue $childPath 'Description')
            if ($childManifest -eq "`0UNREADABLE" -or $childFriendly -eq "`0UNREADABLE" -or $childDescription -eq "`0UNREADABLE") {
                $problems += "duplicate OMNIX add-in key values could not be read: $childPath"
                continue
            }
            # Pair-only only when Manifest is absent/empty: pair
            # + another copy's manifest is that copy's key.
            $owned = ($childManifest.IndexOf("OMNIX.$hostName.vsto", [StringComparison]::OrdinalIgnoreCase) -ge 0) -or
                ([string]::IsNullOrWhiteSpace($childManifest) -and
                 $childFriendly -eq 'OMNIX' -and $childDescription -eq 'OMNIX AI Office')
            if ($owned) { $problems += "all-users (HKLM) OMNIX add-in key exists (administrator must remove it): $childPath" }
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
    # Cap the enumeration: a broken/hostile add-in collection
    # reporting a huge Count must not hang Setup verification.
    try { $count = [Math]::Min([int]$collection.Count, 512); for ($i = 1; $i -le $count; $i++) { try { $items += $collection.Item($i) } catch {} } } catch {}
    [pscustomobject]@{ Collection=$collection; Items=$items }
}

function Verify-Host([string]$hostName, [string]$progId) {
    if (-not (Test-OmnixRegistration $hostName)) { Log "SKIP [$hostName]: no canonical OMNIX VSTO registry registration exists."; return $true }
    $app = $null; $comAddIns = $null; $addinItems = @(); $found = $false; $connected = $false; $matchCount = 0; $matchedAddin = $null
    # Instance ownership: PowerPoint is single-instance (and Excel/Word
    # automation can attach to a running instance), so a host process
    # that already existed before this check is the USER's Office --
    # hiding it, silencing its alerts, diagnostic-connecting into it or
    # Quit()-ing it would close/hide their documents. Setup blocks on
    # running Office up front, but Office can be opened during install
    # and this script is also run standalone for diagnosis. Only an
    # instance this check started may be hidden and quit.
    $processName = switch ($hostName) { 'Excel' { 'EXCEL' } 'Word' { 'WINWORD' } default { 'POWERPNT' } }
    $preExisting = @(Get-Process $processName -ErrorAction SilentlyContinue).Count -gt 0
    if ($preExisting) { Log "INFO [$hostName]: $processName already running; inspecting that instance read-only (no hide/alerts/Quit)." }
    try {
        try { $app = [System.Runtime.InteropServices.Marshal]::GetActiveObject($progId); if ($null -ne $app) { $preExisting = $true } } catch { $app = $null }
        if ($null -eq $app) {
            # GetActiveObject can throw while Office IS running (just
            # opened, ROT not ready, elevated). New-Object would attach
            # to that same singleton, hide it and Quit() the user's
            # session. A running host process with no attach = fail
            # read-only, never create.
            $processName = @{ 'Excel'='EXCEL'; 'Word'='WINWORD'; 'PowerPoint'='POWERPNT' }[$hostName]
            # Session-scoped: another session's Office is not this
            # session's unattachable singleton.
            if (Get-Process -Name $processName -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId }) {
                Log "FAIL [$hostName]: $processName is running but could not be attached read-only; refusing to create/hide/quit the user's Office."
                return $false
            }
            Log "START [$hostName]: creating $progId COM automation object..."
            $app = New-Object -ComObject $progId
            # TOCTOU: Office opened between the process check and
            # here attaches as the user's singleton. UserControl is
            # true only for a user-started instance; if so, treat
            # as pre-existing read-only (no hide/alerts/Quit).
            try {
                if ($app.UserControl) {
                    $preExisting = $true
                    Log "INFO [$hostName]: $progId was opened by the user during verification; verifying read-only."
                }
            } catch {
                # Probe threw (PowerPoint may not expose UserControl):
                # ownership is unproven, so fail closed read-only
                # instead of hiding/Quitting a possible user instance.
                $preExisting = $true
                Log "INFO [$hostName]: UserControl probe failed; verifying read-only."
            }
        }
        if (-not $preExisting) {
            # Race: the user may have opened Office between the
            # process check and COM creation, attaching us to THEIR
            # instance. A visible window or open document means it
            # is theirs: never hide/alert/Quit it.
            try {
                $docCount = 0
                foreach ($prop in @('Workbooks','Documents','Presentations')) {
                    try { $docCount += [int]$app.$prop.Count } catch {}
                }
                if ([bool]$app.Visible -or $docCount -gt 0) {
                    $preExisting = $true
                    Log "INFO [$hostName]: attached instance has visible window/documents; treating as user's Office (read-only)."
                }
            } catch {}
        }
        if (-not $preExisting) {
            try { $app.Visible = $false } catch {}; try { $app.DisplayAlerts = $false } catch {}
        }
        try { Log "INFO [$hostName]: version=$($app.Version)" } catch {}
        $wrapped = Get-ComAddIns $app; $comAddIns = $wrapped.Collection; $addinItems = @($wrapped.Items)
        foreach ($addin in $addinItems) {
            try {
                $description = [string]$addin.Description; $addinProgId = [string]$addin.ProgId
                # Exact canonical ProgId only: any OMNIX-named foreign/dev
                # add-in used to mask the canonical deployment not loading.
                if ($addinProgId -eq 'OMNIX') {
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
            if ($preExisting) {
                Log "DIAGNOSTIC [$hostName]: skipping Connect=true diagnostic inside the user's running $hostName."
                return $false
            }
            Log "DIAGNOSTIC [$hostName]: attempting Connect=true only to capture the actual VSTO load result. This does NOT convert the automatic-load failure into PASS."
            if ($preExisting) { Log "DIAGNOSTIC [$hostName]: skipping Connect=true in the user's running Office instance."; return $false }
            try { $matchedAddin.Connect = $true; Log "DIAGNOSTIC [$hostName]: Connect after manual diagnostic request=$([bool]$matchedAddin.Connect)" }
            catch { Log "ERROR [$hostName]: Connect=true threw $($_.Exception.GetType().FullName): $($_.Exception.Message)"; if ($_.Exception.InnerException) { Log "ERROR [$hostName]: inner=$($_.Exception.InnerException.Message)" } }
            return $false
        }
        Log "PASS [$hostName]: OMNIX discovered and automatically connected."; return $true
    }
    catch { Log "FAIL [$hostName]: verification exception $($_.Exception.GetType().FullName): $($_.Exception.Message)"; return $false }
    finally {
        try { if ($null -ne $app -and -not $preExisting) { $app.Quit() } } catch {}
        foreach ($addin in $addinItems) { Release-ComObject $addin }; Release-ComObject $comAddIns; Release-ComObject $app
        # No WaitForPendingFinalizers: a hung Office finalizer
        # blocked Setup forever with no diagnostic.
        [GC]::Collect()
    }
}

Log '=== OMNIX post-install verification starting ==='
$payloadIdentityPass = Verify-BuildIdentity
if (-not $payloadIdentityPass) { Log 'FAIL: installed payload identity verification failed.'; exit 22 }

$unknownTokens = @($expectedHosts | Where-Object { $_ -notin @('Excel','Word','PowerPoint') })
if ($unknownTokens.Count -gt 0) {
    Log "FAIL: unknown ExpectedHosts token(s): $($unknownTokens -join ', ') (expected Excel/Word/PowerPoint); refusing to verify a silently reduced host set."
    exit 24
}
$expectedHostList = $expectedHosts
foreach ($hostName in $expectedHostList) {
    if (-not (Test-OmnixRegistration $hostName)) {
        Log "FAIL [$hostName]: expected host has no canonical OMNIX registration (registration lost after install)."
        exit 24
    }
}
$shapeResults = @()
foreach ($hostName in @('Excel','Word','PowerPoint')) {
    $shapeResults += [pscustomobject]@{ Host=$hostName; Passed=(Test-RegistrationShape $hostName) }
}
$shapeFailed = @($shapeResults | Where-Object { -not $_.Passed })
if ($shapeFailed.Count -gt 0) {
    Log "FAIL: OMNIX registration shape verification failed for: $(($shapeFailed | ForEach-Object { $_.Host }) -join ', ')"
    exit 24
}

# COM creation can hang on a modal trust prompt: bound each host
# check in a job (120s) instead of hanging Setup forever. The job
# re-runs this script for one host via -HostNames; recursion is
# prevented by OMNIX_VERIFY_JOB.
$results = @()
foreach ($pair in @(@('Excel','Excel.Application'), @('Word','Word.Application'),
                    @('PowerPoint','PowerPoint.Application'))) {
    if ($env:OMNIX_VERIFY_JOB -eq '1' -and $expectedHosts.Count -eq 1 -and
        $pair[0] -ne $expectedHosts[0]) { continue }
    if ($env:OMNIX_VERIFY_JOB -eq '1' -or
        -not (Test-OmnixRegistration $pair[0])) {
        $results += [pscustomobject]@{ Host=$pair[0]; Passed=(Verify-Host $pair[0] $pair[1]) }
        continue
    }
    $job = Start-Job -ScriptBlock {
        param($script, $hostName, $version)
        $env:OMNIX_VERIFY_JOB = '1'
        # Omit -ExpectedVersion when empty: PS 5.1 drops empty
        # native args, leaving a dangling parameter name.
        if ([string]::IsNullOrEmpty($version)) {
            & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned `
                -File $script -HostNames $hostName
        } else {
            & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned `
                -File $script -HostNames $hostName -ExpectedVersion $version
        }
        Write-Output "OMNIX_VERIFY_EXIT=$LASTEXITCODE"
    } -ArgumentList $scriptPath, $pair[0], $ExpectedVersion
    $done = Wait-Job $job -Timeout 120
    if ($null -eq $done) {
        Stop-Job $job -ErrorAction SilentlyContinue
        Log "FAIL [$($pair[0])]: COM verification timed out after 120s (modal prompt or hung Office)."
        $results += [pscustomobject]@{ Host=$pair[0]; Passed=$false }
    } else {
        $childExit = -1
        Receive-Job $job -ErrorAction SilentlyContinue | ForEach-Object {
            if ($_ -match '^OMNIX_VERIFY_EXIT=(-?\d+)$') { $childExit = [int]$Matches[1] }
            else { Write-Host $_ }
        }
        $results += [pscustomobject]@{ Host=$pair[0]; Passed=($childExit -eq 0) }
    }
    Remove-Job $job -Force -ErrorAction SilentlyContinue
}
$registeredHosts = @($results | Where-Object { Test-OmnixRegistration $_.Host }); $failed = @($registeredHosts | Where-Object { -not $_.Passed })
Log "SUMMARY: payload_identity=$payloadIdentityPass registered_hosts=$($registeredHosts.Count) failed=$($failed.Count)"
foreach ($r in $registeredHosts) { Log ("SUMMARY [{0}]: {1}" -f $r.Host, $(if ($r.Passed) {'PASS'} else {'FAIL'})) }
Log '=== OMNIX post-install verification finished ==='
if ($registeredHosts.Count -eq 0) { Log 'FAIL: canonical OMNIX Office registration was not found for any host.'; exit 20 }
if ($failed.Count -gt 0) { exit 21 }
exit 0
