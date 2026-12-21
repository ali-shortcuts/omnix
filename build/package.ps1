# ============================================================================
# package.ps1 — stages the validated VSTO handoff into installer/payload/.
#
# The build step must first create build/compiled-payload/<host>. Packaging no
# longer reads transient src/<host>/bin/Release folders directly. This creates
# a strict boundary: source compilation -> validated immutable handoff -> setup.
#
# Release-safety invariants:
#   * Packaging MUST fail if any host DLL/.vsto/.dll.manifest is missing.
#   * OMNIX.Core.dll MUST be present in the staged payload.
#   * Installed payload identity MUST bind the exact Git source commit to the
#     exact Core + Excel + Word + PowerPoint assembly hashes shipped in setup.
#   * A successful source build is not enough; a hollow installer is a failure.
#   * Only the PUBLIC OMNIX.cer may be staged. No PFX/private key may enter the
#     installer payload or CI artifact.
#   * No .pdb/document files in the payload, and same-named files from the
#     three host handoffs must be byte-identical (flat-payload dedup guard).
#     See docs/SIZE-AUDIT.md.
# ============================================================================
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$handoffRoot = Join-Path $PSScriptRoot 'compiled-payload'
$payload = Join-Path $root 'installer\payload'

if (-not (Test-Path -LiteralPath $handoffRoot -PathType Container)) {
    throw "COMPILED_HANDOFF_GUARD: validated build handoff is missing: $handoffRoot"
}

if (Test-Path $payload) { Remove-Item -Recurse -Force $payload }
New-Item -ItemType Directory -Force -Path $payload | Out-Null

$hosts = @('OMNIX.Excel', 'OMNIX.Word', 'OMNIX.PowerPoint')
$allowedExtensions = @('.dll', '.vsto', '.manifest', '.config')
$copiedSources = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)
# The payload is flat: a shared file (e.g. OMNIX.Core.dll, Newtonsoft.Json.dll)
# arriving from all three host handoffs is staged once. That dedup is only
# safe if every copy is byte-identical, so remember the first hash per name
# and fail closed on any mismatch instead of silently keeping the last copy.
$stagedHashes = @{}

function Copy-PayloadFile([string]$sourcePath) {
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
        throw "Required packaging input is missing: $sourcePath"
    }
    $item = Get-Item -LiteralPath $sourcePath
    if ($item.Length -le 0) {
        throw "Required packaging input is empty: $sourcePath"
    }
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $item.FullName).Hash.ToLowerInvariant()
    if ($stagedHashes.ContainsKey($item.Name)) {
        if ($stagedHashes[$item.Name].Hash -ne $hash) {
            throw "PAYLOAD_DEDUP_GUARD: '$($item.Name)' differs between host handoffs ($($stagedHashes[$item.Name].Source) vs $($item.FullName)). Refusing to stage one copy silently."
        }
    } else {
        $stagedHashes[$item.Name] = @{ Hash = $hash; Source = $item.FullName }
    }
    Copy-Item -LiteralPath $item.FullName -Destination $payload -Force
    [void]$copiedSources.Add($item.FullName)
}

foreach ($hostProject in $hosts) {
    $sourceDir = Join-Path $handoffRoot $hostProject
    if (-not (Test-Path -LiteralPath $sourceDir -PathType Container)) {
        throw "COMPILED_HANDOFF_GUARD: host handoff directory missing: $sourceDir"
    }

    foreach ($requiredName in @(
        "$hostProject.dll",
        "$hostProject.dll.manifest",
        "$hostProject.vsto"
    )) {
        Copy-PayloadFile (Join-Path $sourceDir $requiredName)
    }

    $runtimeFiles = @(Get-ChildItem -LiteralPath $sourceDir -File -ErrorAction Stop | Where-Object {
        $allowedExtensions -contains $_.Extension
    })
    if ($runtimeFiles.Count -lt 3) {
        throw "COMPILED_HANDOFF_GUARD: too few runtime files for $hostProject ($($runtimeFiles.Count))."
    }
    foreach ($file in $runtimeFiles) {
        Copy-PayloadFile $file.FullName
    }
}

$requiredPayload = @(
    'OMNIX.Excel.dll',
    'OMNIX.Excel.dll.manifest',
    'OMNIX.Excel.vsto',
    'OMNIX.Word.dll',
    'OMNIX.Word.dll.manifest',
    'OMNIX.Word.vsto',
    'OMNIX.PowerPoint.dll',
    'OMNIX.PowerPoint.dll.manifest',
    'OMNIX.PowerPoint.vsto',
    'OMNIX.Core.dll'
)
foreach ($name in $requiredPayload) {
    $staged = Join-Path $payload $name
    if (-not (Test-Path -LiteralPath $staged -PathType Leaf)) {
        throw "HOLLOW_INSTALLER_GUARD: required staged payload file is missing: $name"
    }
    if ((Get-Item -LiteralPath $staged).Length -le 0) {
        throw "HOLLOW_INSTALLER_GUARD: staged payload file is empty: $name"
    }
}

$pfxFiles = @(Get-ChildItem (Join-Path $root 'build\cert') -Filter '*.pfx' -File -ErrorAction SilentlyContinue)
if ($pfxFiles.Count -gt 0) {
    throw 'Private signing key file(s) were found under build/cert. OMNIX packaging is fail-closed: remove PFX files and keep the private key in the Windows certificate store.'
}

$cert = Join-Path $root 'build\cert\OMNIX.cer'
if (Test-Path -LiteralPath $cert -PathType Leaf) {
    Copy-Item -LiteralPath $cert -Destination $payload -Force
    Write-Host 'OMNIX.cer staged (public certificate only).'
    # Stage the exact-thumbprint marker the uninstaller needs to remove a
    # DEVELOPMENT certificate from the current-user stores. Without this
    # the uninstaller's cert cleanup is dead code. classify-dev-cert.ps1
    # writes the marker only for a self-signed development certificate
    # (exit 0); a CA/production publisher certificate exits 2 and gets no
    # marker, so uninstall never touches its trust. It runs in a child
    # process because the classifier exits with its classification code.
    $classifyScript = Join-Path $root 'build\classify-dev-cert.ps1'
    $thumbprintMarker = Join-Path $payload 'dev-cert-thumbprint.txt'
    $powerShellExe = (Get-Process -Id $PID).Path
    & $powerShellExe -NoProfile -NonInteractive -File $classifyScript `
        -CertPath (Join-Path $payload 'OMNIX.cer') -OutputPath $thumbprintMarker
    $classifyExit = $LASTEXITCODE
    if ($classifyExit -eq 0) {
        $thumbprint = (Get-Content -LiteralPath $thumbprintMarker -Raw).Trim()
        if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$|^[0-9A-Fa-f]{64}$') {
            throw 'CERT_MARKER_GUARD: dev-cert-thumbprint.txt does not contain a valid hex thumbprint.'
        }
        Write-Host 'dev-cert-thumbprint.txt staged (self-signed development certificate; uninstall removes it from current-user stores).'
    } elseif ($classifyExit -eq 2) {
        if (Test-Path -LiteralPath $thumbprintMarker) { Remove-Item -LiteralPath $thumbprintMarker -Force }
        Write-Host 'Publisher certificate is not self-signed; no dev-cert marker staged (uninstall will not touch certificate stores).'
    } else {
        throw "CERT_MARKER_GUARD: classify-dev-cert.ps1 failed with exit $classifyExit; refusing to package an unclassified publisher certificate."
    }
} else {
    Write-Warning 'No OMNIX.cer found — the installer will run without the development certificate trust helper.'
}

$requiredScripts = @(
    'post-install-verify.ps1',
    'install-vsto-trust.ps1',
    'classify-dev-cert.ps1',
    'office-registration-maintenance.ps1',
    'install-maintenance-task.ps1'
)
foreach ($scriptName in $requiredScripts) {
    $scriptPath = Join-Path $root ("build\" + $scriptName)
    if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
        throw "$scriptName is required for installer verification/maintenance."
    }
    Copy-Item -LiteralPath $scriptPath -Destination $payload -Force
    Write-Host "$scriptName staged."
}

$payloadPrivateKeys = @(Get-ChildItem $payload -Recurse -Filter '*.pfx' -File -ErrorAction SilentlyContinue)
if ($payloadPrivateKeys.Count -gt 0) {
    throw 'Private key detected in installer payload. Packaging aborted.'
}

# Create a deterministic, installed build identity BEFORE the payload inventory is generated.
# This is the cryptographic source -> installed-payload bridge used by real-machine release evidence.
$sourceCommit = (& git -C $root rev-parse HEAD 2>$null).Trim().ToLowerInvariant()
if ($LASTEXITCODE -ne 0 -or $sourceCommit -notmatch '^[0-9a-f]{40}$') {
    throw 'PAYLOAD_IDENTITY_GUARD: could not resolve the exact Git source commit.'
}

function Payload-Hash([string]$name) {
    $path = Join-Path $payload $name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "PAYLOAD_IDENTITY_GUARD: required assembly missing: $name"
    }
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
}

$buildIdentity = [ordered]@{
    TestId = 'OMNIX-BUILD-IDENTITY-001'
    EvidenceSchema = 1
    SourceCommit = $sourceCommit
    CoreSha256 = Payload-Hash 'OMNIX.Core.dll'
    ExcelSha256 = Payload-Hash 'OMNIX.Excel.dll'
    WordSha256 = Payload-Hash 'OMNIX.Word.dll'
    PowerPointSha256 = Payload-Hash 'OMNIX.PowerPoint.dll'
    Scope = 'Exact source commit and primary managed assemblies staged into this installer payload.'
}
$buildIdentityPath = Join-Path $payload 'OMNIX-build-identity.json'
$buildIdentity | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $buildIdentityPath -Encoding ASCII
$identityCheck = Get-Content -LiteralPath $buildIdentityPath -Raw | ConvertFrom-Json
if ($identityCheck.TestId -ne 'OMNIX-BUILD-IDENTITY-001' -or
    [int]$identityCheck.EvidenceSchema -lt 1 -or
    [string]$identityCheck.SourceCommit -ne $sourceCommit -or
    [string]$identityCheck.CoreSha256 -ne (Payload-Hash 'OMNIX.Core.dll')) {
    throw 'PAYLOAD_IDENTITY_GUARD: generated build identity did not round-trip correctly.'
}
Write-Host "Installed payload identity created for source $sourceCommit."

$readmeFirst = Join-Path $payload 'README-first.txt'
@'
OMNIX — what to do next
=======================
1) Close and reopen Excel / Word / PowerPoint.
2) If Office asks whether to trust/install OMNIX the first time, choose
   Install. The OMNIX ribbon tab (right after Home) then loads and is
   selected automatically.
3) Click "Open Workspace" - the panel opens docked to the right of your document.
4) Open Settings inside the panel, choose a provider, paste your API key
   (it is stored encrypted with Windows DPAPI) and press "Test connection".

Office registration maintenance
-------------------------------
During your authorized installation OMNIX detects installed Excel, Word and PowerPoint hosts and
registers only its own per-user VSTO add-in keys. A LIMITED per-user maintenance task may also be
installed to re-scan supported Office hosts at sign-in, so a newly installed supported Office host
can receive the OMNIX registration without reinstalling OMNIX. The task never clears Office
Resiliency/DisabledItems, never changes Trust Center, never elevates, and never reads documents.
You can also run office-registration-maintenance.ps1 manually for repair/audit.

Privacy Mode default is "Ask before sending": before any request goes to a
cloud provider, OMNIX asks you once. "Local Only" keeps data on this PC.

Logs: %LOCALAPPDATA%\OMNIX\logs\
'@ | Set-Content -Path $readmeFirst -Encoding UTF8

# Size/secret hygiene gate over the FINAL staged payload (after cert, scripts,
# build identity and README are added): debug symbols, private keys and
# documents must never reach the installer. README-first.txt is the one
# intentional text file and stays allowed. vstor_redist.exe is added later by
# CI for the Offline variant only and is not present at this point.
$forbiddenExtensions = @('.iss', '.pdb', '.pfx', '.snk', '.key', '.pem',
    '.md', '.doc', '.docx', '.pdf', '.rtf', '.chm', '.odt')
$forbiddenFiles = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Where-Object {
    $forbiddenExtensions -contains $_.Extension.ToLowerInvariant()
})
if ($forbiddenFiles.Count -gt 0) {
    throw "PAYLOAD_HYGIENE_GUARD: forbidden file(s) staged in payload: $(($forbiddenFiles | ForEach-Object { $_.Name }) -join ', '). Debug symbols, private keys and documents must not ship."
}

$payloadFiles = @(Get-ChildItem -LiteralPath $payload -File | Sort-Object Name)
$payloadTotalBytes = [int64](($payloadFiles | Measure-Object -Property Length -Sum).Sum)
Write-Host "Staged $($copiedSources.Count) validated runtime files; payload contains $($payloadFiles.Count) files."
foreach ($file in $payloadFiles) {
    Write-Host ("  {0,-55} {1,12} bytes" -f $file.Name, $file.Length)
}
Write-Host ("Payload total: {0} bytes ({1:N2} MB) before Inno compression; VSTO redistributable not included." -f `
    $payloadTotalBytes, ($payloadTotalBytes / 1MB))

$inventoryDir = Join-Path $root 'build\artifact'
New-Item -ItemType Directory -Force -Path $inventoryDir | Out-Null
$inventory = foreach ($file in $payloadFiles) {
    [ordered]@{
        Name = $file.Name
        SizeBytes = [int64]$file.Length
        Sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash.ToLowerInvariant()
    }
}
$inventory | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $inventoryDir 'payload-inventory.json') -Encoding UTF8

Write-Host 'OMNIX PAYLOAD GATE: PASS — all three Office hosts, OMNIX.Core, installed build identity and maintenance helpers are present.'
