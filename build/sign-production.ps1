# OMNIX production Authenticode signing helper
#
# This script never creates, exports, downloads or stores a private key. It signs only with an
# existing code-signing certificate already available to the current Windows user/machine through
# the normal certificate/key provider. The caller must provision that certificate securely outside
# the repository. Never commit a PFX/password or paste a private key into chat/CI logs.
#
# A successful invocation still does NOT approve release; tools/final-production-gate.ps1 must pass.

[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)]
    [string]$InstallerPath,

    [Parameter(Mandatory=$true)]
    [ValidatePattern('^[0-9A-Fa-f]{40,64}$')]
    [string]$CertificateThumbprint,

    [Parameter(Mandatory=$true)]
    [ValidatePattern('^https://')]
    [string]$TimestampUrl,

    [string]$OutputPath = ".\release-evidence\production-signing.json"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $InstallerPath -PathType Leaf)) { throw "Installer not found: $InstallerPath" }
$installer = Get-Item -LiteralPath $InstallerPath
if ($installer.Length -lt 1MB) { throw "Installer is unexpectedly small: $($installer.Length) bytes" }

# A failed run must never leave a previous OverallPass=true report
# behind as if it described this attempt.
if (Test-Path -LiteralPath $OutputPath -PathType Leaf) {
    Remove-Item -LiteralPath $OutputPath -Force
}
# Refuse an already-signed installer: re-signing a stale Output
# artifact (or one signed by another certificate) must not
# produce fresh-looking production evidence for old bytes.
$existingSignature = Get-AuthenticodeSignature -FilePath $installer.FullName
if ($existingSignature.Status -eq [System.Management.Automation.SignatureStatus]::Valid) {
    throw 'Installer already carries a valid Authenticode signature; refusing to re-sign a possibly stale artifact. Rebuild the unsigned installer first.'
}

$thumb = $CertificateThumbprint.Replace(' ','').ToUpperInvariant()
$cert = $null
foreach ($store in @('Cert:\CurrentUser\My','Cert:\LocalMachine\My')) {
    $candidate = Join-Path $store $thumb
    if (Test-Path -LiteralPath $candidate) {
        $cert = Get-Item -LiteralPath $candidate
        break
    }
}
if ($null -eq $cert) { throw "Signing certificate $thumb was not found in CurrentUser/My or LocalMachine/My." }
if (-not $cert.HasPrivateKey) { throw 'Selected certificate has no accessible private key.' }
if ([string]::Equals($cert.Subject, $cert.Issuer, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Self-signed certificates are not accepted by the OMNIX production signing helper.'
}
if ($cert.NotAfter -le (Get-Date)) { throw 'Signing certificate is expired.' }
if ($cert.NotBefore -gt (Get-Date)) { throw 'Signing certificate is not yet valid.' }

$codeSigningEku = $false
foreach ($eku in @($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })) {
    try {
        foreach ($oid in $eku.EnhancedKeyUsages) {
            if ($oid.Value -eq '1.3.6.1.5.5.7.3.3') { $codeSigningEku = $true }
        }
    } catch { }
}
if (-not $codeSigningEku) { throw 'Selected certificate does not advertise the Code Signing EKU (1.3.6.1.5.5.7.3.3).' }

# signtool identity: the tool executes in the signing context
# with access to the certificate key provider, so any
# signtool.exe found on PATH / under a spoofable env-derived
# kits root must prove it is Microsoft's before it runs.
function Test-SigntoolIdentity([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or
        -not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    $sig = Get-AuthenticodeSignature -FilePath $Path
    if ($sig.Status -ne [System.Management.Automation.SignatureStatus]::Valid) { return $false }
    if ($null -eq $sig.SignerCertificate -or
        $sig.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') { return $false }
    # ProductName of the real SDK signtool is the Windows OS
    # product string, not "signtool": keying on it alone would
    # reject every genuine tool. OriginalFilename (covered by
    # the verified signature) is the discriminating field; a
    # Microsoft-signed other exe renamed to signtool.exe fails it.
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    return ($version.OriginalFilename -eq 'signtool.exe' -or
        $version.FileDescription -match '(?i)sign ?tool' -or
        $version.ProductName -match '(?i)signtool')
}
# A candidate whose folder says x64 is not proof it runs here:
# SDK layouts have shipped wrong-architecture binaries under a
# version folder (10.0.26100.0\x64 signtool.exe failing with
# "not a valid application for this OS platform" on an x64
# runner). Identity alone cannot catch that, so selection also
# checks the PE machine type against this OS and probes the
# tool actually executing before it is trusted with signing;
# a non-runnable candidate falls through to the next version,
# then to the x86 build (runs under WOW64), then to PATH.
function Get-PeMachine([string]$Path) {
    try {
        $stream = [IO.File]::OpenRead($Path)
        try {
            $reader = New-Object IO.BinaryReader($stream)
            if ($reader.ReadUInt16() -ne 0x5A4D) { return 0 }
            $stream.Position = 0x3C
            $peOffset = $reader.ReadInt32()
            if ($peOffset -le 0 -or $peOffset -gt ($stream.Length - 6)) { return 0 }
            $stream.Position = $peOffset
            if ($reader.ReadUInt32() -ne 0x00004550) { return 0 }
            return [int]$reader.ReadUInt16()
        } finally { $stream.Dispose() }
    } catch { return 0 }
}
function Test-SigntoolRunnable([string]$Path) {
    # 0x8664 = AMD64, 0x014C = I386 (WOW64), 0xAA64 = ARM64.
    $machine = Get-PeMachine $Path
    $osArch = [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITEW6432')
    if ([string]::IsNullOrWhiteSpace($osArch)) {
        $osArch = [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE')
    }
    $compatible = switch ($osArch) {
        'AMD64' { $machine -in @(0x8664, 0x014C) }
        'ARM64' { $machine -in @(0xAA64, 0x8664, 0x014C) }
        'x86'   { $machine -eq 0x014C }
        default { $machine -ne 0 }
    }
    if (-not $compatible) { return $false }
    try {
        $probe = Start-Process -FilePath $Path -ArgumentList '/?' `
            -NoNewWindow -Wait -PassThru -ErrorAction Stop
        # signtool /? prints usage and exits 0 or 1; a platform
        # mismatch never starts and throws instead.
        return ($probe.ExitCode -in @(0, 1))
    } catch { return $false }
}
$signtool = $null
$programFilesX86 = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)
if (-not [string]::IsNullOrWhiteSpace($programFilesX86)) {
    $kitsRoot = Join-Path $programFilesX86 'Windows Kits\10\bin'
    if (Test-Path $kitsRoot) {
        $found = @(Get-ChildItem -Path $kitsRoot -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue)
        # Newest SDK version first, native arch before x86.
        $candidates = @(
            $found | Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } | Sort-Object FullName -Descending
            $found | Where-Object { $_.FullName -match '\\arm64\\signtool\.exe$' } | Sort-Object FullName -Descending
            $found | Where-Object { $_.FullName -match '\\x86\\signtool\.exe$' } | Sort-Object FullName -Descending
        )
        foreach ($candidate in $candidates) {
            if ((Test-SigntoolIdentity $candidate.FullName) -and
                (Test-SigntoolRunnable $candidate.FullName)) {
                $signtool = $candidate.FullName
                break
            }
        }
    }
}
if ([string]::IsNullOrWhiteSpace($signtool)) {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd -and (Test-SigntoolIdentity $cmd.Source) -and
        (Test-SigntoolRunnable $cmd.Source)) { $signtool = $cmd.Source }
}
if ([string]::IsNullOrWhiteSpace($signtool)) {
    throw 'No identity-verified Microsoft signtool.exe was found. Install the Windows SDK signing tools.'
}

$beforeHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $installer.FullName).Hash.ToLowerInvariant()

# /sha1 chooses the provisioned certificate; no private-key file/password appears on the command line.
# RFC3161 SHA-256 timestamping keeps the signature verifiable after the leaf certificate expires.
$signOutput = & $signtool sign /sha1 $thumb /fd SHA256 /tr $TimestampUrl /td SHA256 /v $installer.FullName 2>&1
$signExit = $LASTEXITCODE
if ($signExit -ne 0) {
    $safe = ($signOutput | Select-Object -Last 30) -join [Environment]::NewLine
    throw "signtool sign failed (exit=$signExit).`n$safe"
}

$verifyOutput = & $signtool verify /pa /all /v $installer.FullName 2>&1
$verifyExit = $LASTEXITCODE
if ($verifyExit -ne 0) {
    $safe = ($verifyOutput | Select-Object -Last 30) -join [Environment]::NewLine
    throw "signtool verify failed (exit=$verifyExit).`n$safe"
}

$signature = Get-AuthenticodeSignature -FilePath $installer.FullName
if ($signature.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
    throw "PowerShell Authenticode verification is not Valid (status=$($signature.Status))."
}
if ($null -eq $signature.SignerCertificate) { throw 'No signer certificate is visible after signing.' }
if ([string]$signature.SignerCertificate.Thumbprint -ne $thumb) {
    throw 'The resulting signer thumbprint does not match the requested production certificate.'
}
if ($null -eq $signature.TimeStamperCertificate) { throw 'The resulting signature has no timestamp certificate.' }

$afterHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $installer.FullName).Hash.ToLowerInvariant()
if ($beforeHash -eq $afterHash) { throw 'Installer hash did not change after Authenticode signing; signing result is suspicious.' }

$outDir = Split-Path -Parent $OutputPath
if ($outDir) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

$report = [ordered]@{
    TestId = 'PRODUCTION-AUTHENTICODE-001'
    EvidenceSchema = 1
    TimestampUtc = (Get-Date).ToUniversalTime().ToString('o')
    InstallerFileName = $installer.Name
    SizeBytes = [int64](Get-Item -LiteralPath $installer.FullName).Length
    Sha256BeforeSigning = $beforeHash
    Sha256AfterSigning = $afterHash
    SignatureStatus = [string]$signature.Status
    SignerSubject = [string]$signature.SignerCertificate.Subject
    SignerIssuer = [string]$signature.SignerCertificate.Issuer
    SignerThumbprint = [string]$signature.SignerCertificate.Thumbprint
    SelfSigned = [string]::Equals($signature.SignerCertificate.Subject, $signature.SignerCertificate.Issuer, [StringComparison]::OrdinalIgnoreCase)
    Timestamped = ($null -ne $signature.TimeStamperCertificate)
    TimestampUrl = $TimestampUrl
    PrivateKeyExportedByScript = $false
    OverallPass = $true
}
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $OutputPath -Encoding UTF8
$report | ConvertTo-Json -Depth 6
exit 0
