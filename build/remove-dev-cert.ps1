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
#
# Physical-store rule (PR209 a564b93 root cause): every CurrentUser store
# except Personal/My is a LOGICAL collection that inherits the matching
# LocalMachine physical store. Opening logical CurrentUser TrustedPublisher
# or Root therefore enumerates the administrator-provisioned LocalMachine
# copy too; trying to remove that inherited copy from this per-user,
# unelevated uninstaller is Access denied, and logical read-back can never
# be absent while the LocalMachine copy correctly survives. This helper
# therefore opens ONLY the physical CurrentUser .Default member store
# (CertOpenStore CERT_STORE_PROV_PHYSICAL_W, provider 14, flags
# CERT_SYSTEM_STORE_CURRENT_USER | CERT_STORE_OPEN_EXISTING_FLAG, plus
# CERT_STORE_READONLY_FLAG for read-back). That handle cannot see or delete
# LocalMachine, GroupPolicy, SmartCard or My copies at any elevation.
# Physical presence/read-back is cross-checked against the .Default store
# registry key HKCU\Software\Microsoft\SystemCertificates\<store>\
# Certificates\<SHA1 thumbprint> (read-only; the key is never deleted
# directly). This helper therefore:
#   * removes by exact thumbprint via the physical X509Store, then REOPENS
#     that physical store and verifies absence (read-back proof);
#   * falls back to certutil.exe invoked directly by absolute System32
#     path (no cmd /C quoting layer, no PATH lookup) with -Silent, then
#     verifies again;
#   * exits 10 if an owned development certificate is still present, so
#     the uninstaller logs a loud UNINSTALL_WARNING instead of silence.
#
# Ownership / store boundaries (never widen these):
#   * Only the physical CurrentUser .Default TrustedPublisher and Root stores are touched.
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
param([Parameter(Mandatory=$true)][string]$InstallDir,
      [string]$Thumbprint)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Write-RemovalLine([string]$Text) {
    $line = "DEV_CERT_REMOVAL $Text"
    Write-Output $line
    try {
        # Known folder first (matches src/installer), env fallback.
        $knownLocalAppData = [Environment]::GetFolderPath('LocalApplicationData')
        $logRoot = if (-not [string]::IsNullOrWhiteSpace($knownLocalAppData) -and $knownLocalAppData -match '^[A-Za-z]:[\\/]|^\\\\') {
            Join-Path $knownLocalAppData 'OMNIX\logs'
        } elseif ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA) -or
            $env:LOCALAPPDATA -notmatch '^[A-Za-z]:[\\/]|^\\\\') { # ui0837d27 fully-qualified env only
            Join-Path $InstallDir 'logs'
        } else { Join-Path $env:LOCALAPPDATA 'OMNIX\logs' }
        [void][IO.Directory]::CreateDirectory($logRoot)
        $stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
        [IO.File]::AppendAllText((Join-Path $logRoot 'install-debug.log'),
            "$stamp  $line`r`n", [Text.Encoding]::UTF8)
    } catch { }
}

function Test-PhysicalCertPresent([string]$StoreName, [string]$Thumbprint) {
    if ($StoreName -notin @('TrustedPublisher', 'Root')) { throw "store not allowed: $StoreName" }
    $key = 'HKCU:\Software\Microsoft\SystemCertificates\' + $StoreName + '\Certificates\' + $Thumbprint
    return (Test-Path -LiteralPath $key)
}

function Open-PhysicalCurrentUserStore([string]$StoreName, [bool]$ReadOnly) {
    if ($StoreName -notin @('TrustedPublisher', 'Root')) { throw "store not allowed: $StoreName" }
    if (-not ('Omnix.CertStoreNative' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace Omnix {
  public static class CertStoreNative {
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CertOpenStore(
        IntPtr lpszStoreProvider, uint dwMsgAndCertEncodingType,
        IntPtr hCryptProv, uint dwFlags, string pvPara);
    [DllImport("crypt32.dll", SetLastError = true)]
    public static extern IntPtr CertDuplicateStore(IntPtr hCertStore);
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CertCloseStore(IntPtr hCertStore, uint dwFlags);
  }
}
'@
    }
    # CERT_STORE_PROV_PHYSICAL_W = (LPCSTR)14. The provider argument is an
    # integer cast to a pointer, never a Unicode string. pvPara is the
    # Unicode physical name "<logical store>\.Default".
    # Flags: CERT_SYSTEM_STORE_CURRENT_USER (0x00010000) |
    # CERT_STORE_OPEN_EXISTING_FLAG (0x00004000), plus
    # CERT_STORE_READONLY_FLAG (0x00008000) for read-back only.
    $flags = [uint32]0x00014000
    if ($ReadOnly) { $flags = [uint32]0x0001C000 }
    $handle = [Omnix.CertStoreNative]::CertOpenStore(
        [IntPtr]14, 0, [IntPtr]::Zero, $flags, ($StoreName + '\.Default'))
    if ($handle -eq [IntPtr]::Zero) {
        return @{ Store = $null; Win32Error = [Runtime.InteropServices.Marshal]::GetLastWin32Error() }
    }
    # X509Store(IntPtr) handle ownership is not documented as taking or
    # duplicating the handle. Hand it a duplicate and close our original:
    # safe under either semantics, with no possible double-close.
    $duplicate = [Omnix.CertStoreNative]::CertDuplicateStore($handle)
    try {
        if ($duplicate -eq [IntPtr]::Zero) {
            $err = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
            throw "CertDuplicateStore failed for CurrentUser\$StoreName\.Default (Win32 $err)."
        }
        $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($duplicate)
    } finally {
        [void][Omnix.CertStoreNative]::CertCloseStore($handle, 0)
    }
    return @{ Store = $store; Win32Error = 0 }
}

function Test-VerifiedAbsent([string]$StoreName, [string]$Thumbprint) {
    if (Test-PhysicalCertPresent $StoreName $Thumbprint) { return $false }
    # Registry absence is the physical .Default oracle. Cross-check with a
    # fresh read-only physical handle when it opens; a not-yet-created
    # store (common for Root) is absence, not a failure. Never consult the
    # logical store: an inherited LocalMachine copy would still appear.
    try {
        $opened = Open-PhysicalCurrentUserStore $StoreName $true
        if ($null -ne $opened.Store) {
            $store = $opened.Store
            try {
                $found = $store.Certificates.Find('FindByThumbprint', $Thumbprint, $false)
                return ($found.Count -eq 0)
            } finally { $store.Close() }
        }
    } catch { }
    return $true
}

function Remove-ViaX509Store([string]$StoreName, [string]$Thumbprint) {
    if (-not (Test-PhysicalCertPresent $StoreName $Thumbprint)) { return 0 }
    $opened = Open-PhysicalCurrentUserStore $StoreName $false
    if ($null -eq $opened.Store) {
        throw "CertOpenStore physical CurrentUser\$StoreName\.Default failed (Win32 $($opened.Win32Error))."
    }
    $store = $opened.Store
    try {
        # Do NOT call Open() on this store: the handle is already open with the
        # physical-store flags above; OpenFlags cannot express this store.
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
    # SystemDirectory, not spoofable $env:SystemRoot.
    $certutil = Join-Path ([Environment]::SystemDirectory) 'certutil.exe'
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
    if (-not [IO.Path]::IsPathRooted($InstallDir)) {
        $InstallDir = [Environment]::ExpandEnvironmentVariables($InstallDir)
        if ($InstallDir -match '(^|[\\/])%[^%\\/]+%') { throw "InstallDir contains an undefined environment variable: $InstallDir" }
    }
    $InstallDir = [IO.Path]::GetFullPath($InstallDir)

    if (-not [string]::IsNullOrWhiteSpace($Thumbprint)) {
        # Pending/rotated mode: the thumbprint comes from the
        # pending record / previous marker, NOT the current
        # OMNIX.cer, so identity is proven against the store copy
        # itself: present copies must be the self-signed CN=OMNIX
        # dev certificate or nothing is touched. Absent in both
        # stores is verified-absent (nothing to delete). The
        # installer used to certutil-delete any hex thumbprint
        # planted in the user-writable pending file.
        $thumbprint = $Thumbprint.Trim().Replace(' ', '').ToUpperInvariant()
        if ($thumbprint -notmatch '^[0-9A-F]{40}$') {
            Write-RemovalLine 'FAILED skipped=invalid-pending-thumbprint (not a hex thumbprint; no store touched)'
            exit 10
        }
        foreach ($storeName in @('TrustedPublisher', 'Root')) {
            if (-not (Test-PhysicalCertPresent $storeName $thumbprint)) { continue }
            $opened = Open-PhysicalCurrentUserStore $storeName $true
            if ($null -eq $opened.Store) {
                Write-RemovalLine "FAILED skipped=identity-mismatch-pending store=CurrentUser\$storeName (store copy unreadable; no store touched)"
                exit 10
            }
            $store = $opened.Store
            try {
                $found = $store.Certificates.Find('FindByThumbprint', $thumbprint, $false)
                if ($found.Count -eq 0) {
                    Write-RemovalLine "FAILED skipped=identity-mismatch-pending store=CurrentUser\$storeName (registry present, store copy missing; no store touched)"
                    exit 10
                }
                $candidate = $found[0]
                $selfSigned = [string]::Equals($candidate.Subject, $candidate.Issuer, [StringComparison]::OrdinalIgnoreCase)
                $isOmnixSubject = ($candidate.Subject -match '(^|,\s*)CN=OMNIX(,|$)')
                if (-not $selfSigned -or -not $isOmnixSubject) {
                    Write-RemovalLine ("FAILED skipped=identity-mismatch-pending store=CurrentUser\$storeName subject=" + $candidate.Subject + " selfSigned=$selfSigned omnixSubject=$isOmnixSubject (no store touched)")
                    exit 10
                }
            } finally { $store.Close() }
        }
        Write-RemovalLine "note=pending-thumbprint identity verified (self-signed CN=OMNIX or already absent: $thumbprint)"
    } else {
    $markerPath = Join-Path $InstallDir 'dev-cert-thumbprint.txt'
    $cerPathEarly = Join-Path $InstallDir 'OMNIX.cer'
    if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
        # Marker deleted/quarantined but OMNIX.cer present: the
        # bundled cer still identifies the dev certificate
        # exactly. Deriving its thumbprint (self-signed CN=OMNIX
        # only; a production/CA cer stays untouched) removes a
        # cert that previously stranded silently in
        # TrustedPublisher+Root with a clean uninstall report.
        if (Test-Path -LiteralPath $cerPathEarly -PathType Leaf) {
            $bundledEarly = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cerPathEarly)
            $selfSignedEarly = [string]::Equals($bundledEarly.Subject, $bundledEarly.Issuer, [StringComparison]::OrdinalIgnoreCase)
            $isOmnixEarly = ($bundledEarly.Subject -match '(^|,\s*)CN=OMNIX(,|$)')
            if ($selfSignedEarly -and $isOmnixEarly) {
                $thumbprint = $bundledEarly.Thumbprint.ToUpperInvariant()
                Write-RemovalLine "note=marker-missing (deriving thumbprint from bundled self-signed CN=OMNIX cer: $thumbprint)"
            } else {
                Write-RemovalLine 'skipped=no-dev-cert-marker (bundled cer is not the self-signed CN=OMNIX dev certificate; no store touched)'
                exit 0
            }
        } else {
            Write-RemovalLine 'skipped=no-dev-cert-marker (production certificate or already cleaned; no store touched)'
            exit 0
        }
    } else {
        $thumbprint = (Get-Content -LiteralPath $markerPath -Raw).Trim().Replace(' ', '').ToUpperInvariant()
        if ($thumbprint -notmatch '^[0-9A-F]{40}$') {
            Write-RemovalLine 'FAILED skipped=invalid-marker (not a hex thumbprint; no store touched)'
            exit 10
        }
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
        # Partial install: OMNIX.cer is gone but the marker
        # remains. The marker is user-writable, so a planted
        # thumbprint must not delete somebody else's certificate:
        # prove identity against the store copy itself, exactly
        # like the pending/rotated -Thumbprint path. Absent in
        # both stores is verified-absent (nothing to delete).
        foreach ($storeName in @('TrustedPublisher', 'Root')) {
            if (-not (Test-PhysicalCertPresent $storeName $thumbprint)) { continue }
            $opened = Open-PhysicalCurrentUserStore $storeName $true
            if ($null -eq $opened.Store) {
                Write-RemovalLine "FAILED skipped=identity-mismatch-marker-cer-missing store=CurrentUser\$storeName (store copy unreadable; no store touched)"
                exit 10
            }
            $store = $opened.Store
            try {
                $found = $store.Certificates.Find('FindByThumbprint', $thumbprint, $false)
                if ($found.Count -eq 0) {
                    Write-RemovalLine "FAILED skipped=identity-mismatch-marker-cer-missing store=CurrentUser\$storeName (registry present, store copy missing; no store touched)"
                    exit 10
                }
                $candidate = $found[0]
                $selfSigned = [string]::Equals($candidate.Subject, $candidate.Issuer, [StringComparison]::OrdinalIgnoreCase)
                $isOmnixSubject = ($candidate.Subject -match '(^|,\s*)CN=OMNIX(,|$)')
                if (-not $selfSigned -or -not $isOmnixSubject) {
                    Write-RemovalLine ("FAILED skipped=identity-mismatch-marker-cer-missing store=CurrentUser\$storeName subject=" + $candidate.Subject + " selfSigned=$selfSigned omnixSubject=$isOmnixSubject (no store touched)")
                    exit 10
                }
            } finally { $store.Close() }
        }
        Write-RemovalLine "note=bundled-cer-missing (marker thumbprint identity verified against store copy: $thumbprint)"
    }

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
            $presentBefore = Test-PhysicalCertPresent $storeName $thumbprint
            if (-not $presentBefore) {
                # No physical CurrentUser copy. An inherited LocalMachine
                # copy may still show in the logical store; it is not ours
                # to remove and must not fail this per-user uninstall.
                $method = 'none-physical-absent'
            } else {
                try {
                    $removed = Remove-ViaX509Store $storeName $thumbprint
                    $method = "x509-physical-store(removed=$removed)"
                } catch {
                    $storeError = ($_.Exception.Message -replace '\s+', ' ')
                    $method = 'x509-physical-store-failed'
                }
                if (Test-PhysicalCertPresent $storeName $thumbprint) {
                    # certutil -user also targets only the physical HKCU
                    # store; it is the fallback if Add-Type/CertOpenStore
                    # is unavailable (for example Constrained Language).
                    try {
                        $method = $method + '+' + (Remove-ViaCertutil $storeName $thumbprint)
                    } catch {
                        $storeError = $storeError + ' certutil=' + ($_.Exception.Message -replace '\s+', ' ')
                    }
                }
                if (Test-PhysicalCertPresent $storeName $thumbprint) {
                    # One bounded retry: a store handle held by a dying
                    # deployment process can make the first removal a no-op.
                    Start-Sleep -Milliseconds 500
                    try {
                        $removed = Remove-ViaX509Store $storeName $thumbprint
                        $method = $method + "+retry-x509-physical-store(removed=$removed)"
                    } catch {
                        $storeError = $storeError + ' retry=' + ($_.Exception.Message -replace '\s+', ' ')
                    }
                }
                if (Test-PhysicalCertPresent $storeName $thumbprint) {
                    try {
                        $method = $method + '+retry-' + (Remove-ViaCertutil $storeName $thumbprint)
                    } catch {
                        $storeError = $storeError + ' retry-certutil=' + ($_.Exception.Message -replace '\s+', ' ')
                    }
                }
            }
        } catch {
            $storeError = ($_.Exception.Message -replace '\s+', ' ')
        }
        $verifiedAbsent = $false
        try { $verifiedAbsent = Test-VerifiedAbsent $storeName $thumbprint }
        catch { $storeError = $storeError + ' readback=' + ($_.Exception.Message -replace '\s+', ' ') }
        Write-RemovalLine ("store=CurrentUser\$storeName presentBefore=" +
            $(if ($presentBefore) { 'yes' } else { 'no' }) +
            " scope=physical-current-user-default method=$method verifiedAbsent=" + $(if ($verifiedAbsent) { 'yes' } else { 'no' }) +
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
