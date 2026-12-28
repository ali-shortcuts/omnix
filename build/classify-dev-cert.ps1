# Classifies the manifest-signing public certificate bundled with a development build.
# Exit 0: self-signed development certificate; thumbprint written to OutputPath.
# Exit 2: CA/non-self-signed certificate; installer must NOT modify trust stores.
# Exit 1: invalid/unreadable certificate.

[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$CertPath,
    [Parameter(Mandatory=$true)][string]$OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try {
    if (-not (Test-Path -LiteralPath $CertPath)) { throw "Certificate not found." }
    $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($CertPath)
    # A passwordless PFX renamed OMNIX.cer loads here and would be
    # distributed in the installer: public certificate only.
    if ($cert.HasPrivateKey) {
        throw "Certificate file contains a private key; refusing to stage it. Export the public .cer only."
    }

    $isSelfSigned = [string]::Equals(
        $cert.Subject,
        $cert.Issuer,
        [StringComparison]::OrdinalIgnoreCase)

    # Identity must agree with remove-dev-cert.ps1: it only removes a
    # self-signed CN=OMNIX certificate. Staging a marker for any other
    # self-signed cert stranded it at uninstall (identity exit 10).
    $isOmnixSubject = ($cert.Subject -match '(^|,\s*)CN=OMNIX(,|$)')
    if ($isSelfSigned -and -not $isOmnixSubject) {
        throw "Self-signed certificate subject is not CN=OMNIX; refusing to stage a dev-cert marker the uninstaller would reject."
    }

    if (-not $isSelfSigned) {
        # A production/CA-signed publisher certificate relies on the normal Windows trust chain.
        # The OMNIX installer must never add it to Root/TrustedPublisher itself.
        exit 2
    }

    $dir = Split-Path -Parent $OutputPath
    if ($dir) { [void][IO.Directory]::CreateDirectory($dir) }
    Set-Content -LiteralPath $OutputPath -Value $cert.Thumbprint -Encoding ASCII
    exit 0
}
catch {
    Write-Error $_.Exception.Message
    exit 1
}
