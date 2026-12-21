# ============================================================================
# remove-dev-cert.ps1 -- uninstall-time removal of the OMNIX DEVELOPMENT
# publisher certificate from the CURRENT-USER trust stores only.
#
# Why this helper exists (PR209 windows-smoke): the uninstaller used to fire
#   cmd /C certutil -f -user -delstore TrustedPublisher "<thumbprint>"
# and only log the exit code. The certificate survived uninstall in
# CurrentUser\TrustedPublisher and nothing verified the result, so the
# failure was invisible until the smoke assertion read the store back.
# Microsoft also documents certutil as a developer/IT tool that is not
# recommended for production code; the supported path is the X509Store API
# (the same API the smoke harness uses to pre-trust, with no UI dialog).
# This helper therefore:
#   * removes by exact thumbprint via X509Store, then REOPENS each store
#     and verifies the certificate is actually absent (read-back proof);
#   * falls back to certutil.exe invoked directly by absolute System32
#     path (no cmd /C quoting layer, no PATH lookup) with -Silent, then
#     verifies again;
#   * exits 10 if an owned development certificate is still present, so
#     the uninstaller logs a loud UNINSTALL_WARNING instead of silence.
#
# Ownership / store boundaries (never widen these):
#   * Only CurrentUser\TrustedPublisher and CurrentUser\Root are touched.
#     LocalMachine stores are administrator-provisioned trust shared by
#     every user; this per-user uninstaller must never remove them.
#     CurrentUser\My holds the (possibly non-exportable) signing key and
#     is never touched.
#   * Removal is bound to the exact thumbprint in dev-cert-thumbprint.txt,
#     which package.ps1 stages ONLY for a self-signed development
#     certificate (classify-dev-cert.ps1). A CA/production publisher
#     certificate gets no marker and is never removed.
#   * When OMNIX.cer is present beside the marker, its thumbprint must
#     equal the marker, it must be self-signed, and its subject must carry
#     CN=OMNIX; otherwise nothing is removed (a tampered or foreign
#     marker can never delete somebody else's certificate). Foreign
#     certificates -- including a pre-existing publisher certificate with
#     any other thumbprint -- are never touched. The identical OMNIX
#     development certificate is OMNIX trust material for this product,
#     so its current-user copies are removed even if the user accepted
#     the trust prompt or pre-trusted it before install.
#   * No marker (production build, or marker already gone) is a clean
#     no-op exit 0. This helper never adds/imports any certificate.
#
# Exit codes: 0 = nothing owned to remove (no marker: production build),
#               or verified absent everywhere;
#             10 = marker present but invalid / identity mismatch, owned
#               development certificate still present, or error. A present
#               marker that cannot be honoured is never a silent skip.
# Output: one DEV_CERT_REMOVAL line per store for the installer log.
#   Lines go to the SUCCESS stream (Write-Output), the channel Inno
#   ExecAndLogOutput captures from the child stdout pipe and the only
#   channel the setup-powershell acceptance probe proves. The host
#   stream is not stdout: from a hidden console-less child of a
#   GUI parent it need not reach the pipe at all, which is how the
#   bec20c4 smoke lost every DEV_CERT_REMOVAL evidence line. Each line is
#   ALSO appended directly to install-debug.log (best effort), like the
#   other staged helpers that own their log file, so the evidence
#   survives even if output capture regresses.
# Windows PowerShell 5.1 compatible, ASCII only.
# ============================================================================
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$InstallDir)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Write-RemovalLine([string]$Text) {
    $line = "DEV_CERT_REMOVAL $Text"
    Write-Output $line
    try {
        $logRoot = if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
            Join-Path $InstallDir 'logs'
        } else { Join-Path $env:LOCALAPPDATA 'OMNIX\logs' }
        [void][IO.Directory]::CreateDirectory($logRoot)
        $stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
        [IO.File]::AppendAllText((Join-Path $logRoot 'install-debug.log'),
            "$stamp  $line`r`n", [Text.Encoding]::UTF8)
    } catch { }
}

function Test-CertPresent([string]$StoreName, [string]$Thumbprint) {
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($StoreName, 'CurrentUser')
    try {
        $store.Open('ReadOnly')
        $found = $store.Certificates.Find('FindByThumbprint', $Thumbprint, $false)
        return ($found.Count -gt 0)
    } finally { $store.Close() }
}

function Remove-ViaX509Store([string]$StoreName, [string]$Thumbprint) {
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($StoreName, 'CurrentUser')
    try {
        $store.Open('ReadWrite')
        $found = $store.Certificates.Find('FindByThumbprint', $Thumbprint, $false)
        $count = $found.Count
        # Index the collection explicitly: @($found) enumeration of an
        # X509Certificate2Collection is a PowerShell wrapping subtlety
        # this helper must not depend on; $found[$i] is the documented
        # shape and always yields an X509Certificate2 for Remove.
        for ($i = 0; $i -lt $count; $i++) { $store.Remove($found[$i]) }
        return $count
    } finally { $store.Close() }
}

function Remove-ViaCertutil([string]$StoreName, [string]$Thumbprint) {
    # Direct absolute-path invocation, bounded wait, captured output.
    # The thumbprint is validated hex before this point, so it can never
    # smuggle extra arguments; no shell quoting layer is involved at all.
    $certutil = Join-Path $env:SystemRoot 'System32\certutil.exe'
    if (-not (Test-Path -LiteralPath $certutil -PathType Leaf)) { return 'certutil-missing' }
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $certutil
    $startInfo.Arguments = '-f -user -Silent -delstore ' + $StoreName + ' ' + $Thumbprint
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    [void]$process.Start()
    $outTask = $process.StandardOutput.ReadToEndAsync()
    $errTask = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit(30000)) {
        try { $process.Kill() } catch { }
        return 'certutil-timeout'
    }
    try { [void][System.Threading.Tasks.Task]::WaitAll(@($outTask, $errTask), 5000) } catch { }
    return ('certutil-exit=' + $process.ExitCode)
}

try {
    $InstallDir = $InstallDir.Trim().Trim('"').Trim()
    if ([string]::IsNullOrWhiteSpace($InstallDir)) { throw 'InstallDir is empty.' }
    $InstallDir = [Environment]::ExpandEnvironmentVariables($InstallDir)
    if ($InstallDir -match '(^|[\\/])%[^%\\/]+%') { throw "InstallDir contains an undefined environment variable: $InstallDir" }
    $InstallDir = [IO.Path]::GetFullPath($InstallDir)

    $markerPath = Join-Path $InstallDir 'dev-cert-thumbprint.txt'
    if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
        Write-RemovalLine 'skipped=no-dev-cert-marker (production certificate or already cleaned; no store touched)'
        exit 0
    }
    $thumbprint = (Get-Content -LiteralPath $markerPath -Raw).Trim().Replace(' ', '').ToUpperInvariant()
    if ($thumbprint -notmatch '^[0-9A-F]{40}$|^[0-9A-F]{64}$') {
        Write-RemovalLine 'FAILED skipped=invalid-marker (not a hex thumbprint; no store touched)'
        exit 10
    }

    $cerPath = Join-Path $InstallDir 'OMNIX.cer'
    if (Test-Path -LiteralPath $cerPath -PathType Leaf) {
        $bundled = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cerPath)
        $selfSigned = [string]::Equals($bundled.Subject, $bundled.Issuer, [StringComparison]::OrdinalIgnoreCase)
        $isOmnixSubject = ($bundled.Subject -match '(^|,\s*)CN=OMNIX(,|$)')
        if ($bundled.Thumbprint.ToUpperInvariant() -ne $thumbprint -or -not $selfSigned -or -not $isOmnixSubject) {
            Write-RemovalLine ("FAILED skipped=identity-mismatch marker=$thumbprint bundled=" + $bundled.Thumbprint +
                " selfSigned=$selfSigned omnixSubject=$isOmnixSubject (no store touched)")
            exit 10
        }
    } else {
        # Partial install: OMNIX.cer is gone but the packaging-staged
        # marker remains. The marker is only ever staged for the OMNIX
        # development certificate, so exact-thumbprint removal proceeds.
        Write-RemovalLine 'note=bundled-cer-missing (removing by exact staged marker thumbprint only)'
    }

    $failures = @()
    foreach ($storeName in @('TrustedPublisher', 'Root')) {
        # Per-store isolation: an exception in one store leg must never
        # skip the other store or suppress its evidence line. On a throw,
        # fall back to certutil for that store and still read back.
        $presentBefore = $false
        $method = 'none'
        $storeError = ''
        try {
            $presentBefore = Test-CertPresent $storeName $thumbprint
            if ($presentBefore) {
                $removed = Remove-ViaX509Store $storeName $thumbprint
                $method = "x509store(removed=$removed)"
                if (Test-CertPresent $storeName $thumbprint) {
                    $method = $method + '+' + (Remove-ViaCertutil $storeName $thumbprint)
                }
                if (Test-CertPresent $storeName $thumbprint) {
                    # One bounded retry: a store handle held by a dying
                    # deployment process can make the first removal a no-op.
                    Start-Sleep -Milliseconds 500
                    $removed = Remove-ViaX509Store $storeName $thumbprint
                    $method = $method + "+retry-x509store(removed=$removed)"
                }
            }
        } catch {
            $storeError = ($_.Exception.Message -replace '\s+', ' ')
            try {
                $method = $method + '+' + (Remove-ViaCertutil $storeName $thumbprint)
            } catch {
                $storeError = $storeError + ' certutil=' + ($_.Exception.Message -replace '\s+', ' ')
            }
        }
        $verifiedAbsent = $false
        try { $verifiedAbsent = -not (Test-CertPresent $storeName $thumbprint) }
        catch { $storeError = $storeError + ' readback=' + ($_.Exception.Message -replace '\s+', ' ') }
        Write-RemovalLine ("store=CurrentUser\$storeName presentBefore=" +
            $(if ($presentBefore) { 'yes' } else { 'no' }) +
            " method=$method verifiedAbsent=" + $(if ($verifiedAbsent) { 'yes' } else { 'no' }) +
            $(if ($storeError) { " error=$storeError" } else { '' }))
        if (-not $verifiedAbsent) { $failures += $storeName }
    }
    if ($failures.Count -gt 0) {
        Write-RemovalLine ("FAILED stillPresentIn=" + ($failures -join ','))
        exit 10
    }
    exit 0
} catch {
    Write-RemovalLine ('FAILED error=' + ($_.Exception.Message -replace '\s+', ' '))
    exit 10
}
