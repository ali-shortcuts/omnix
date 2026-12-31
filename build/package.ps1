# ============================================================================
# package.ps1 -- stages the validated VSTO handoff into installer/payload/.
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
param(
    # Release packaging fails on a dirty tree / missing publisher
    # certificate; local dev packaging must opt out explicitly.
    [switch]$AllowDirtyTree,
    [switch]$AllowMissingCertificate,
    [string]$Version = '0.3'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$handoffRoot = Join-Path $PSScriptRoot 'compiled-payload'
$payload = Join-Path $root 'installer\payload'

# Resolve HEAD robustly in CI and locally. The previous form
# (& git ... | Select-Object -First 1, gated on $LASTEXITCODE)
# resolved '' on the windows-smoke runner under
# $ErrorActionPreference='Stop' (pwsh native-command preference /
# pipeline exit-code semantics), while build-with-fallbacks.ps1
# (EAP='Continue') stamped the real commit -- so the handoff
# guard compared a real commit against '' and always failed.
# Capture git output directly, scope EAP to Continue for the
# probe, and let the 40-hex shape be the proof. CI fallback:
# OMNIX_SOURCE_SHA (exact checked-out head, if a workflow sets
# it) then GITHUB_SHA; a fallback that is not the handoff commit
# (e.g. a PR merge SHA) still fails the guard closed.
function Resolve-OmnixHeadCommit {
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $candidate = & git -C $root rev-parse HEAD 2>$null
        foreach ($line in @($candidate)) {
            $text = ([string]$line).Trim().ToLowerInvariant()
            if ($text -match '^[0-9a-f]{40}$') { return $text }
        }
    } catch { }
    finally { $ErrorActionPreference = $previousEap }
    foreach ($envName in @('OMNIX_SOURCE_SHA', 'GITHUB_SHA')) {
        $value = [Environment]::GetEnvironmentVariable($envName)
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            $text = $value.Trim().ToLowerInvariant()
            if ($text -match '^[0-9a-f]{40}$') { return $text }
        }
    }
    return ''
}

if (-not (Test-Path -LiteralPath $handoffRoot -PathType Container)) {
    throw "COMPILED_HANDOFF_GUARD: validated build handoff is missing: $handoffRoot"
}

# Fail closed before any recursive delete: the payload path must be exactly
# <repo>/installer/payload, never a misresolved relative/root path.
$expectedPayload = [IO.Path]::GetFullPath((Join-Path $root 'installer\payload'))
if ([IO.Path]::GetFullPath($payload) -ne $expectedPayload) {
    throw "PAYLOAD_PATH_GUARD: refusing to clear unexpected payload path: $payload"
}
# -LiteralPath: a checkout path containing [ ] wildcard-expands
# without it. A junctioned payload must lose only the link:
# Remove-Item -Recurse through a junction clears the TARGET.
function Remove-TreeNoFollow([string]$Path) {
    # Link-safe clear: Remove-Item -Recurse through ANY junction
    # in the tree (not only the root) clears its target.
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if ($null -eq $item) {
        # Broken junction: Test-Path/Get-Item miss it, yet it
        # blocks New-Item. Delete the link itself via .NET.
        if ([IO.Directory]::Exists($Path) -or [IO.File]::Exists($Path)) {
            try { [IO.Directory]::Delete($Path, $false) }
            catch { [IO.File]::Delete($Path) }
        }
        return
    }
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        Remove-Item -LiteralPath $Path -Force
        return
    }
    if ($item.PSIsContainer) {
        foreach ($child in @(Get-ChildItem -LiteralPath $Path -Force)) {
            Remove-TreeNoFollow $child.FullName
        }
    }
    Remove-Item -LiteralPath $Path -Force
}
# Validate the handoff identity BEFORE clearing/staging anything:
# staging first and throwing later left a complete stale payload
# on disk that a manual ISCC run would silently reuse.
$earlyHandoffPath = Join-Path $handoffRoot 'handoff.json'
if (-not (Test-Path -LiteralPath $earlyHandoffPath -PathType Leaf)) {
    throw 'COMPILED_HANDOFF_GUARD: handoff.json is missing; rebuild with build/build-with-fallbacks.ps1 instead of packaging a stale compiled-payload.'
}
$earlyHandoff = Get-Content -LiteralPath $earlyHandoffPath -Raw -Encoding UTF8 | ConvertFrom-Json
$earlyHead = Resolve-OmnixHeadCommit
if ([string]$earlyHandoff.TestId -ne 'OMNIX-COMPILED-HANDOFF-001' -or
    $earlyHead -eq '' -or
    [string]$earlyHandoff.SourceCommit -ne $earlyHead) {
    throw "COMPILED_HANDOFF_GUARD: handoff was built from '$($earlyHandoff.SourceCommit)', not HEAD '$earlyHead'; rebuild before packaging."
}
if ([string]$earlyHandoff.Configuration -ne 'Release') {
    throw "COMPILED_HANDOFF_GUARD: handoff Configuration is '$($earlyHandoff.Configuration)', not Release; refusing to package a Debug build as release."
}
if ($null -eq $earlyHandoff.Files -or @($earlyHandoff.Files).Count -eq 0) {
    throw 'COMPILED_HANDOFF_GUARD: handoff.json carries no per-file hashes; rebuild with build/build-with-fallbacks.ps1 so every staged file can be verified.'
}
$handoffFileHashes = @{}
foreach ($entry in @($earlyHandoff.Files)) {
    $handoffFileHashes["$($entry.Host)/$($entry.Name)"] = [string]$entry.Sha256
}

Remove-TreeNoFollow $payload
[void][IO.Directory]::CreateDirectory($payload)

$hosts = @('OMNIX.Excel', 'OMNIX.Word', 'OMNIX.PowerPoint')
# .lic: VSTO manifest generation emits development-license.lic into
    # bin\Release and lists it in the signed application manifest; dropping
    # it breaks Inno/deployment (PR209 windows-smoke line 92).
    $allowedExtensions = @('.dll', '.vsto', '.manifest', '.config', '.lic')
$copiedSources = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)
# The payload is flat: a shared file (e.g. OMNIX.Core.dll, Newtonsoft.Json.dll)
# arriving from all three host handoffs is staged once. That dedup is only
# safe if every copy is byte-identical, so remember the first hash per name
# and fail closed on any mismatch instead of silently keeping the last copy.
$stagedHashes = @{}

# GAC/PIA assemblies that must never ship: Office PIA interop types are
# embedded (EmbedInteropTypes=True) and VSTO/WPF/.NET Framework assemblies
# bind from the GAC/framework directory. Every such reference is explicitly
# Private=False in the .csproj files, but staging also excludes them by name
# (defense in depth: a build machine that resolves a reference outside the
# GAC, or a transitive dependency of the one copy-local VSTO assembly, must
# not leak Microsoft.Office.Tools.*.dll into the payload). The sole
# intentional exception is Microsoft.Office.Tools.Common.v4.0.Utilities.dll
# (Private=True in all three host projects). The final PAYLOAD_GAC_GUARD
# below remains as the fail-closed backstop over the finished payload.
$forbiddenPayloadPatterns = @(
    'Microsoft.Office.Interop.*.dll',
    'Office.dll',
    'stdole.dll',
    'Microsoft.Office.Tools.dll',
    'Microsoft.Office.Tools.*.dll',
    'Microsoft.VisualStudio.Tools.*.dll',
    'PresentationCore.dll',
    'PresentationFramework.dll',
    'WindowsBase.dll',
    'System.dll',
    'System.*.dll'
)
function Test-GacPayloadAssembly([string]$name) {
    if ($name -eq 'Microsoft.Office.Tools.Common.v4.0.Utilities.dll') { return $false }
    foreach ($pattern in $forbiddenPayloadPatterns) {
        if ($name -like $pattern) { return $true }
    }
    return $false
}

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
    $gacExcluded = @($runtimeFiles | Where-Object { Test-GacPayloadAssembly $_.Name })
    foreach ($file in $gacExcluded) {
        Write-Host "Excluded GAC/VSTO runtime assembly from payload staging: $($file.Name) ($hostProject handoff; Private=False, binds from the GAC)."
    }
    $runtimeFiles = @($runtimeFiles | Where-Object { -not (Test-GacPayloadAssembly $_.Name) })
    if ($runtimeFiles.Count -lt 3) {
        throw "COMPILED_HANDOFF_GUARD: too few runtime files for $hostProject ($($runtimeFiles.Count))."
    }
    # Exact filename allowlist + per-file handoff hash: staging
    # every .dll/.config that happens to sit in the handoff let an
    # extra/stale unsigned file ship, and only Core was ever
    # compared to the handoff identity.
    $allowedNames = @(
        "$hostProject.dll", "$hostProject.dll.manifest",
        "$hostProject.vsto", "$hostProject.dll.config",
        'OMNIX.Core.dll', 'Newtonsoft.Json.dll',
        'Microsoft.Office.Tools.Common.v4.0.Utilities.dll',
        'development-license.lic'
    )
    foreach ($file in $runtimeFiles) {
        if ($allowedNames -notcontains $file.Name) {
            throw "PAYLOAD_ALLOWLIST_GUARD: unexpected file '$($file.Name)' in $hostProject handoff; refusing to stage a file the build does not produce."
        }
        $expectedHash = $handoffFileHashes["$hostProject/$($file.Name)"]
        $actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash.ToLowerInvariant()
        if ([string]::IsNullOrWhiteSpace($expectedHash) -or $expectedHash -ne $actualHash) {
            throw "COMPILED_HANDOFF_GUARD: '$($file.Name)' in $hostProject handoff does not match its handoff hash; rebuild instead of packaging a swapped/stale file."
        }
        Copy-PayloadFile $file.FullName
    }
}

# Excluding a GAC assembly from staging is only safe if the signed VSTO
# application manifest does not list it as a deployment file; otherwise
# VSTOInstaller would fail on the missing file at install time. With
# Private=False honoured, manifests list only OMNIX assemblies,
# Newtonsoft.Json and Microsoft.Office.Tools.Common.v4.0.Utilities. If a
# manifest still names a GAC assembly, fail here instead of shipping a
# payload that cannot deploy.
foreach ($manifestFile in @(Get-ChildItem -LiteralPath $payload -Filter '*.dll.manifest' -File)) {
    $manifestText = Get-Content -LiteralPath $manifestFile.FullName -Raw
    $manifestGacFiles = @([regex]::Matches($manifestText, 'codebase="([^"]+)"') | ForEach-Object {
        (($_.Groups[1].Value -replace '\\', '/') -split '/')[-1]
    } | Where-Object { Test-GacPayloadAssembly $_ } | Sort-Object -Unique)
    if ($manifestGacFiles.Count -gt 0) {
        throw "PAYLOAD_GAC_GUARD: application manifest $($manifestFile.Name) lists GAC/PIA assemblie(s) as deployment file(s): $($manifestGacFiles -join ', '). Private=False was not honoured by the build; fix the reference instead of staging the assembly."
    }
    # Every file the signed manifest lists must actually be staged
    # (PR209: development-license.lic was listed but dropped by the
    # extension allowlist, surfacing only at Inno compile/deployment).
    $manifestListed = @([regex]::Matches($manifestText, '(?:codebase|name)="([^"]+)"') | ForEach-Object {
        (($_.Groups[1].Value -replace '\\', '/') -split '/')[-1]
    } | Where-Object { $_ -match '\.(dll|lic|config|manifest)$' } | Sort-Object -Unique)
    $manifestMissing = @($manifestListed | Where-Object {
        -not (Test-GacPayloadAssembly $_) -and
        -not (Test-Path -LiteralPath (Join-Path $payload $_) -PathType Leaf)
    })
    if ($manifestMissing.Count -gt 0) {
        throw "PAYLOAD_MANIFEST_GUARD: application manifest $($manifestFile.Name) lists deployment file(s) not staged in payload: $($manifestMissing -join ', '). Stage them (check the extension allowlist) instead of shipping an undeployable payload."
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

# -LiteralPath + no SilentlyContinue: in a bracket-path checkout
# the wildcard scan missed build/cert entirely and packaging
# succeeded despite a private key there (fail-closed gate).
$pfxDir = Join-Path $root 'build\cert'
$pfxFiles = @()
if (Test-Path -LiteralPath $pfxDir -PathType Container) {
    $pfxFiles = @(Get-ChildItem -LiteralPath $pfxDir -Filter '*.pfx' -File)
}
if ($pfxFiles.Count -gt 0) {
    throw 'Private signing key file(s) were found under build/cert. OMNIX packaging is fail-closed: remove PFX files and keep the private key in the Windows certificate store.'
}

$cert = Join-Path $root 'build\cert\OMNIX.cer'
if (Test-Path -LiteralPath $cert -PathType Leaf) {
    # Classify BEFORE staging: a private-key-bearing file renamed
    # OMNIX.cer must never even enter the payload folder.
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
        -CertPath $cert -OutputPath $thumbprintMarker
    $classifyExit = $LASTEXITCODE
    if ($classifyExit -eq 0) {
        $thumbprint = (Get-Content -LiteralPath $thumbprintMarker -Raw).Trim()
        if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$') {
            throw 'CERT_MARKER_GUARD: dev-cert-thumbprint.txt does not contain a valid hex thumbprint.'
        }
        Write-Host 'dev-cert-thumbprint.txt staged (self-signed development certificate; uninstall removes its physical CurrentUser .Default copies).'
    } elseif ($classifyExit -eq 2) {
        if (Test-Path -LiteralPath $thumbprintMarker) { Remove-Item -LiteralPath $thumbprintMarker -Force }
        Write-Host 'Publisher certificate is not self-signed; no dev-cert marker staged (uninstall will not touch certificate stores).'
    } else {
        throw "CERT_MARKER_GUARD: classify-dev-cert.ps1 failed with exit $classifyExit; refusing to package an unclassified publisher certificate."
    }
    Copy-Item -LiteralPath $cert -Destination $payload -Force
    Write-Host 'OMNIX.cer staged (public certificate only).'
} else {
    if (-not $AllowMissingCertificate) {
        throw 'CERT_GUARD: OMNIX.cer is missing; refusing to package an installer without the publisher certificate (pass -AllowMissingCertificate only for local dev).'
    }
    Write-Warning 'No OMNIX.cer found -- the installer will run without the development certificate trust helper.'
}

# Only scripts the installer/uninstaller or the user actually run from the
# install folder. classify-dev-cert.ps1 is deliberately NOT staged: it runs
# at packaging time (above, from build\) and only its output marker
# (dev-cert-thumbprint.txt) ships; nothing at install/uninstall/runtime
# executes a staged copy, so shipping it was dead payload (1,307 bytes).
# See docs/SIZE-AUDIT.md.
$requiredScripts = @(
    'post-install-verify.ps1',
    'install-vsto-trust.ps1',
    'office-registration-maintenance.ps1',
    'install-maintenance-task.ps1',
    # Uninstall-time development-certificate removal (X509Store, verified
    # read-back). Without staging it, the uninstaller falls back to raw
    # certutil -- the exact unverified path that left the certificate in
    # CurrentUser\TrustedPublisher in PR209 windows-smoke.
    'remove-dev-cert.ps1'
)
foreach ($scriptName in $requiredScripts) {
    $scriptPath = Join-Path $root ("build\" + $scriptName)
    if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
        throw "$scriptName is required for installer verification/maintenance."
    }
    Copy-Item -LiteralPath $scriptPath -Destination $payload -Force
    Write-Host "$scriptName staged."
}

# The one-click diagnostic the docs/support flow tell the user to run must
# actually ship in the install folder; previously it lived only in the repo.
$diagnosePath = Join-Path $root 'tools\OMNIX-Diagnose.bat'
if (-not (Test-Path -LiteralPath $diagnosePath -PathType Leaf)) {
    throw 'OMNIX-Diagnose.bat is required for installed diagnostics.'
}
Copy-Item -LiteralPath $diagnosePath -Destination $payload -Force
Write-Host 'OMNIX-Diagnose.bat staged.'

# LiteralPath + no SilentlyContinue: a [ ] checkout path or an
# unreadable subtree silently skipped the private-key gate.
$payloadPrivateKeys = @(Get-ChildItem -LiteralPath $payload -Recurse -Filter '*.pfx' -File -ErrorAction Stop)
if ($payloadPrivateKeys.Count -gt 0) {
    throw 'Private key detected in installer payload. Packaging aborted.'
}

# Create a deterministic, installed build identity BEFORE the payload inventory is generated.
# This is the cryptographic source -> installed-payload bridge used by real-machine release evidence.
$sourceCommit = Resolve-OmnixHeadCommit
if ($sourceCommit -notmatch '^[0-9a-f]{40}$') {
    throw 'PAYLOAD_IDENTITY_GUARD: could not resolve the exact Git source commit.'
}
# Dirty = tracked CONTENT differs from HEAD. The previous probe
# (git status --porcelain --untracked-files=no) failed this guard
# on the windows-smoke runner after a clean checkout + build, with
# no path named, so the cause was undiagnosable from CI logs.
# git diff HEAD --ignore-cr-at-eol asks the exact release-evidence
# question -- is any tracked source content different from the
# stamped commit -- ignoring CR-only line-ending rewrites (git
# normalizes those itself under text=auto; they are not a source
# change). Untracked build output stays excluded, as before.
# build-with-fallbacks.ps1 stamps handoff SourceDirty with the
# identical probe so the two guards can never disagree. The throw
# names the dirty paths (bounded) and the git exit code.
# Same EAP scoping as Resolve-OmnixHeadCommit: a git stderr line
# must not throw under EAP='Stop' and skip the dirty check.
$previousEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    $dirtyPaths = @(& git -C $root diff --name-only --ignore-cr-at-eol HEAD -- 2>$null |
        Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    $dirtyExit = $LASTEXITCODE
} catch {
    $dirtyPaths = @()
    $dirtyExit = 1
} finally { $ErrorActionPreference = $previousEap }
$sourceDirty = ($dirtyExit -ne 0 -or $dirtyPaths.Count -gt 0)
if ($sourceDirty -and -not $AllowDirtyTree) {
    $named = @($dirtyPaths | Select-Object -First 20) -join ', '
    if ($dirtyPaths.Count -gt 20) { $named += " (+$($dirtyPaths.Count - 20) more)" }
    if (-not $named) { $named = '(no paths; git probe failed)' }
    throw "PAYLOAD_IDENTITY_GUARD: working tree is dirty (git exit $dirtyExit; tracked content differs from HEAD: $named); refusing to package release evidence from uncommitted source (pass -AllowDirtyTree only for local dev)."
}
if ($sourceDirty) {
    Write-Warning 'Working tree is dirty: payload identity is stamped SourceDirty=true and must not be used as release evidence.'
}

# Refuse a stale compiled-payload handoff: build-with-fallbacks.ps1 stamps
# handoff.json with the commit it built; packaging a different HEAD would
# bind old binaries to a new commit identity.
$handoffPath = Join-Path $handoffRoot 'handoff.json'
if (-not (Test-Path -LiteralPath $handoffPath -PathType Leaf)) {
    throw 'COMPILED_HANDOFF_GUARD: handoff.json is missing; rebuild with build/build-with-fallbacks.ps1 instead of packaging a stale compiled-payload.'
}
$handoff = Get-Content -LiteralPath $handoffPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ([string]$handoff.TestId -ne 'OMNIX-COMPILED-HANDOFF-001' -or
    [string]$handoff.SourceCommit -ne $sourceCommit) {
    throw "COMPILED_HANDOFF_GUARD: handoff was built from '$($handoff.SourceCommit)', not HEAD '$sourceCommit'; rebuild before packaging."
}
if ([bool]$handoff.SourceDirty) {
    $sourceDirty = $true
    if (-not $AllowDirtyTree) {
        throw 'PAYLOAD_IDENTITY_GUARD: compiled handoff was built from a dirty tree; refusing to package.'
    }
}
if ([string]$handoff.Configuration -ne 'Release') {
    throw "COMPILED_HANDOFF_GUARD: handoff Configuration is '$($handoff.Configuration)', not Release; refusing to package a Debug build as release."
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
    SourceDirty = [bool]$sourceDirty
    Version = $Version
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
    [string]$identityCheck.CoreSha256 -ne (Payload-Hash 'OMNIX.Core.dll') -or
    [string]$identityCheck.CoreSha256 -ne [string]$handoff.CoreSha256 -or
    [string]$identityCheck.ExcelSha256 -ne [string]$handoff.ExcelSha256 -or
    [string]$identityCheck.WordSha256 -ne [string]$handoff.WordSha256 -or
    [string]$identityCheck.PowerPointSha256 -ne [string]$handoff.PowerPointSha256) {
    throw 'PAYLOAD_IDENTITY_GUARD: generated build identity did not round-trip correctly.'
}
Write-Host "Installed payload identity created for source $sourceCommit."

$readmeFirst = Join-Path $payload 'README-first.txt'
@'
OMNIX -- what to do next
=======================
1) Close and reopen Excel / Word / PowerPoint.
2) If Office asks whether to trust/install OMNIX the first time, choose
   Install. The OMNIX ribbon tab (right after Home) then loads and is
   selected automatically.
3) Click "Open Workspace" - the panel opens docked to the right of your document.
4) Open Settings inside the panel, choose a provider, paste your API key
   (it is stored encrypted with Windows DPAPI) and press "Test model(s)".

Office registration maintenance
-------------------------------
During your authorized installation OMNIX detects installed Excel, Word and PowerPoint hosts and
registers only its own per-user VSTO add-in keys. A LIMITED per-user maintenance task may also be
installed to re-scan supported Office hosts at sign-in, so a newly installed supported Office host
can receive the OMNIX registration without reinstalling OMNIX. The task never clears Office
Resiliency/DisabledItems, never changes Trust Center, never elevates, and never reads documents.
You can also run office-registration-maintenance.ps1 manually for repair/audit.

Privacy Mode default on a fresh install is "Cloud Allowed". Change it in
Settings to "Ask before sending" (OMNIX asks once before cloud requests)
or "Local Only" (data stays on this PC). Existing choices survive upgrades.

Logs: %LOCALAPPDATA%\OMNIX\logs\
If the OMNIX tab does not appear, double-click OMNIX-Diagnose.bat in this
folder and send a screenshot of its window plus omnix-bugs.json.
'@ | Set-Content -LiteralPath $readmeFirst -Encoding UTF8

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

# GAC/PIA leak gate (backstop): staging above excludes GAC assemblies by
# name and every such reference is Private=False in the .csproj files, so
# none may ever be present here. If one still reaches the final payload by
# any other path, fail packaging loudly instead of silently adding
# megabytes (the Excel PIA alone is ~1.4 MB) for assemblies that must
# never ship. The one intentional exception is
# Microsoft.Office.Tools.Common.v4.0.Utilities.dll (Private=True in all
# three host projects, deduplicated to a single staged copy).
$gacLeaks = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Where-Object {
    Test-GacPayloadAssembly $_.Name
})
if ($gacLeaks.Count -gt 0) {
    throw "PAYLOAD_GAC_GUARD: GAC/PIA assemblie(s) staged in payload: $(($gacLeaks | ForEach-Object { $_.Name }) -join ', '). PIA types are embedded and VSTO/WPF bind from the GAC (Private=False); these must not ship; see docs/SIZE-AUDIT.md."
}

# Payload manifest shipped in the installer: the next upgrade
# reads the PREVIOUS manifest at ssInstall and deletes
# previously-shipped files the new payload dropped. Relative
# paths, recursing subdirs: [Files] installs recursesubdirs, so
# a top-level-only manifest left every dropped subdir file
# orphaned through all later upgrades.
# Sweep-name guard: the installer's orphan/targeted sweep
# only deletes payload-shaped NAMES (OMNIX* or the exact
# known helper/dependency names in installer.iss
# PayloadNameAllowed), because the unsigned manifest can
# be planted with copyable identity lines plus a user file
# name. A future staged file outside that shape would
# orphan on upgrade/uninstall instead of being swept, so
# fail packaging here and extend both lists together.
$sweepKnownNames = @('newtonsoft.json.dll',
    'microsoft.office.tools.common.v4.0.utilities.dll',
    'development-license.lic', 'readme-first.txt',
    'dev-cert-thumbprint.txt', 'post-install-verify.ps1',
    'install-vsto-trust.ps1',
    'office-registration-maintenance.ps1',
    'install-maintenance-task.ps1', 'remove-dev-cert.ps1',
    'classify-dev-cert.ps1',
    'payload-manifest.txt')
# Extension precision (ui0707d27): generic
# .txt/.json/.bat/.ps1/.lic/.cer sweep
# extensions let a user OMNIX-notes.txt be
# swept; only the exact root artifacts below
# plus OMNIX. code names sweep now.
# Exact code-name precision (ui0737d27):
# any OMNIX.<anything> code extension swept
# a user OMNIX.notes.dll; only the 13
# shipped root code names plus the fa-IR
# satellite sweep now (OMNIX.* under
# runtimes\win-x64\native refused),
# mirroring PayloadNameAllowed.
# Fallback helper logs (ui0807d27) are
# runtime-only ({app}\logs\*.log when
# LocalAppData is unusable), never staged:
# this guard rightly rejects a staged
# logs\*.log, and the installer targeted
# sweep deletes the exact seven (ui0907d27) names.
$sweepExactCodeNames = @(
    'omnix.core.dll', 'omnix.excel.dll',
    'omnix.excel.vsto',
    'omnix.excel.dll.manifest',
    'omnix.excel.dll.config',
    'omnix.word.dll', 'omnix.word.vsto',
    'omnix.word.dll.manifest',
    'omnix.word.dll.config',
    'omnix.powerpoint.dll',
    'omnix.powerpoint.vsto',
    'omnix.powerpoint.dll.manifest',
    'omnix.powerpoint.dll.config')
$sweepExactOmnixNames = @(
    'omnix-payload-manifest.txt',
    'omnix-build-identity.json',
    'omnix-diagnose.bat', 'omnix.cer')
$unsweepable = @(Get-ChildItem -LiteralPath $payload -Recurse -File |
    Where-Object {
        $lower = $_.Name.ToLowerInvariant()
        # Known helper/dependency names ship flat at
        # the payload root and the installer sweep
        # allows them root-only (ui0607d27); a known
        # name staged in a subfolder would orphan.
        $atRoot = $_.DirectoryName -eq $payload
        # OMNIX code names sweep only as the
        # exact root list, plus the fa-IR
        # satellite OMNIX.Core.resources.dll
        # (ui0637d27 shape, ui0737d27 exact
        # names); any other OMNIX* file
        # staged would orphan, so fail here.
        $relDir = $_.DirectoryName.Substring(
            $payload.Length).TrimStart('\', '/')
        -not (($atRoot -and
               $lower.StartsWith('omnix.') -and
               $sweepExactCodeNames -contains
                   $lower) -or
              (($relDir -eq 'fa-IR') -and
               $lower -eq
                   'omnix.core.resources.dll') -or
              ($atRoot -and
               $sweepExactOmnixNames -contains
                   $lower) -or
              ($atRoot -and
               $sweepKnownNames -contains $lower))
    })
if ($unsweepable.Count -gt 0) {
    throw "PAYLOAD_SWEEP_NAME_GUARD: staged file(s) the installer sweep would never remove: $(($unsweepable | ForEach-Object { $_.Name }) -join ', '). Rename to OMNIX* or extend PayloadNameAllowed in installer.iss and this guard together."
}

$payloadManifest = Join-Path $payload 'OMNIX-payload-manifest.txt'
$manifestLines = @(@(Get-ChildItem -LiteralPath $payload -Recurse -File | ForEach-Object {
    $_.FullName.Substring($payload.Length).TrimStart('\', '/') }) +
    @('OMNIX-payload-manifest.txt',
    'payload-manifest.txt') |
    Sort-Object -Unique)
# MANIFEST_INTEGRITY seal: last line #sha256=<hex of every
# byte before it> (CRLF lines, ASCII, no BOM). The installer
# verifies it fail-closed on every load, so a planted,
# truncated or corrupted manifest loads empty and no sweep
# runs on it. Tamper-evidence only, not authenticity: real
# signing needs a stable keypair (private in Ali/CI custody,
# public pinned in installer.iss), never a committed key.
# The seal below is computed over ASCII bytes: a non-ASCII
# staged filename would be lossily written as '?' in both
# body and hash, so the seal would verify over a corrupted
# name the sweep can never match. Fail closed instead.
foreach ($manifestLine in $manifestLines) {
    if ($manifestLine -match '[^\x00-\x7F]') {
        throw "MANIFEST_ASCII_GUARD: non-ASCII payload manifest line '$manifestLine' cannot be sealed as ASCII; rename the staged file."
    }
}
$manifestBody = ($manifestLines -join "`r`n") + "`r`n"
$manifestSha = [System.Security.Cryptography.SHA256]::Create()
try {
    $manifestHash = ([System.BitConverter]::ToString(
        $manifestSha.ComputeHash(
            [System.Text.Encoding]::ASCII.GetBytes($manifestBody))) -replace '-', '').ToLowerInvariant()
} finally { $manifestSha.Dispose() }
$sealedManifest = $manifestBody + '#sha256=' +
    $manifestHash + "`r`n"
[System.IO.File]::WriteAllText($payloadManifest,
    $sealedManifest, [System.Text.Encoding]::ASCII)
# payload-manifest.txt (same sealed body) drives the
# installer's stale-payload sweep; both names are listed
# in each manifest so neither sweep deletes the other.
[System.IO.File]::WriteAllText(
    (Join-Path $payload 'payload-manifest.txt'),
    $sealedManifest, [System.Text.Encoding]::ASCII)

$payloadFiles = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName)
$payloadTotalBytes = [int64](($payloadFiles | Measure-Object -Property Length -Sum).Sum)
Write-Host "Staged $($copiedSources.Count) validated runtime files; payload contains $($payloadFiles.Count) files."
foreach ($file in $payloadFiles) {
    Write-Host ("  {0,-55} {1,12} bytes" -f $file.FullName.Substring($payload.Length + 1), $file.Length)
}
Write-Host ("Payload total: {0} bytes ({1:N2} MB) before Inno compression; VSTO redistributable not included." -f `
    $payloadTotalBytes, ($payloadTotalBytes / 1MB))

$inventoryDir = Join-Path $root 'build\artifact'
# Literal directory creation: -Path wildcard-expands a bracket
# checkout path and can create the inventory folder elsewhere.
[System.IO.Directory]::CreateDirectory($inventoryDir) | Out-Null
$inventory = foreach ($file in $payloadFiles) {
    [ordered]@{
        Name = $file.FullName.Substring($payload.Length + 1)
        SizeBytes = [int64]$file.Length
        Sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash.ToLowerInvariant()
    }
}
$inventory | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $inventoryDir 'payload-inventory.json') -Encoding UTF8

Write-Host 'OMNIX PAYLOAD GATE: PASS -- all three Office hosts, OMNIX.Core, installed build identity and maintenance helpers are present.'
