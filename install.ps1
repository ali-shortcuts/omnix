# OMNIX v0.4 one-line install.
#
#   irm https://raw.githubusercontent.com/ali-shortcuts/omnix/main/install.ps1 | iex
#
# Downloads the Lite installer from the latest GitHub release,
# verifies its SHA-256 against that release's SHA256SUMS.txt, and
# only then runs it. If the hash does not match, nothing is run.
# After this first install, updates happen inside OMNIX itself:
# the Update badge at the top of the pane downloads the new Lite
# installer, verifies its SHA-256, and starts it.
#
# Safety: exactly one Lite asset and one SHA256SUMS.txt, download
# URLs must be this repo's GitHub release URLs (never an arbitrary
# host an API response points at), asset sizes are bounded and
# checked, duplicate/conflicting checksum entries abort, and the
# caller's session settings are restored afterwards (irm|iex runs
# in the user's own PowerShell session). The whole body runs in
# a child scope so no variable ($repo, $release, $tmp, ...)
# overwrites the caller's own, and re-running it is idempotent:
# a fresh GUID temp folder, verified download, and the installer
# itself handles upgrade/repair of an existing OMNIX.
& {
$omnixOldErrorAction = $ErrorActionPreference
$omnixOldProtocol = [Net.ServicePointManager]::SecurityProtocol
$ErrorActionPreference = 'Stop'
try {
    [Net.ServicePointManager]::SecurityProtocol =
        [Net.ServicePointManager]::SecurityProtocol -bor
        [Net.SecurityProtocolType]::Tls12

    if ($env:OS -ne 'Windows_NT') {
        throw 'OMNIX installs on Windows only (Microsoft Office add-in). Nothing was installed.'
    }
    $repo = 'ali-shortcuts/omnix'
    $headers = @{ 'User-Agent' = 'OMNIX-install' }
    # -UseBasicParsing: Windows PowerShell 5.1 without it can fail
    # or prompt on the IE engine's first-run configuration.
    $release = Invoke-RestMethod -UseBasicParsing -Headers $headers `
        "https://api.github.com/repos/$repo/releases/latest"
    $liteAssets = @($release.assets |
        Where-Object { $_.name -match '^OMNIX-Setup-[0-9]+\.[0-9]+-Lite\.exe$' })
    $sumsAssets = @($release.assets |
        Where-Object { $_.name -eq 'SHA256SUMS.txt' })
    if ($liteAssets.Count -ne 1 -or $sumsAssets.Count -ne 1) {
        throw 'OMNIX Lite installer or SHA256SUMS.txt not found (or not unique) in the latest release. Nothing was installed.'
    }
    $lite = $liteAssets[0]
    $sums = $sumsAssets[0]

    # Only this repo's release-download URLs over HTTPS. A
    # compromised or spoofed API response must not be able to
    # point the download at an internal or third-party host.
    $urlPrefix = "https://github.com/$repo/releases/download/"
    foreach ($asset in @($lite, $sums)) {
        $url = [string]$asset.browser_download_url
        # Exact shape <prefix><tag>/<file>: a bare prefix check
        # also accepted .../download/../../<other path>, which
        # the HTTP stack normalizes away from this release.
        $rest = ''
        if ($url.StartsWith($urlPrefix,
                [StringComparison]::OrdinalIgnoreCase)) {
            $rest = $url.Substring($urlPrefix.Length)
        }
        if ($rest -notmatch '^[^/\\%]+/[^/\\%]+$' -or
            $rest -match '(^|/)\.\.?(/|$)') {
            throw "Unexpected download URL for $($asset.name). Nothing was installed."
        }
    }
    # Bounded sizes: Lite is a few MB, Offline is tens of MB;
    # anything beyond these caps is not an OMNIX release asset.
    if ($lite.size -le 0 -or $lite.size -gt 512MB -or
        $sums.size -le 0 -or $sums.size -gt 1MB) {
        throw 'Release asset size is out of bounds. Nothing was installed.'
    }

    $tempRoot = $env:TEMP
    if ([string]::IsNullOrWhiteSpace($tempRoot)) {
        $tempRoot = [IO.Path]::GetTempPath()
    }
    $tmp = Join-Path $tempRoot ('omnix-install-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    try {
        $exe = Join-Path $tmp $lite.name
        $sumsFile = Join-Path $tmp 'SHA256SUMS.txt'
        # Checksums first (tiny): if there is no unique entry
        # for the Lite installer, the executable is never even
        # downloaded. The tag is API-supplied text printed to
        # the user's terminal: strip anything non-printable so
        # it cannot carry terminal escape sequences.
        $tag = ([string]$release.tag_name) -replace '[^ -~]', ''
        Invoke-WebRequest -UseBasicParsing -Headers $headers `
            -MaximumRedirection 5 `
            $sums.browser_download_url -OutFile $sumsFile
        if ((Get-Item $sumsFile).Length -gt 1MB) {
            throw 'Downloaded file size does not match the release. Installer was not run.'
        }

        # SHA256SUMS.txt lines: "<sha256>  <file name>" (name may
        # carry a leading * for binary mode). Match the exact
        # installer name; conflicting duplicate entries abort
        # instead of first-one-wins.
        $expectedHashes = @()
        foreach ($line in Get-Content $sumsFile) {
            if ($line -match '^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$' -and
                $Matches[2] -eq $lite.name) {
                $expectedHashes += $Matches[1].ToLower()
            }
        }
        $expectedHashes = @($expectedHashes | Select-Object -Unique)
        if ($expectedHashes.Count -ne 1) {
            throw "SHA256SUMS.txt has no unique entry for $($lite.name). Installer was not run."
        }
        Write-Host "Downloading $($lite.name) ($tag)..."
        Invoke-WebRequest -UseBasicParsing -Headers $headers `
            -MaximumRedirection 5 `
            $lite.browser_download_url -OutFile $exe
        if ((Get-Item $exe).Length -ne $lite.size) {
            throw 'Downloaded file size does not match the release. Installer was not run.'
        }
        $actual = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
        if ($actual -ne $expectedHashes[0]) {
            throw 'SHA256 mismatch. Installer was not run.'
        }
        Write-Host 'SHA-256 verified. Starting the installer...'
        $proc = Start-Process $exe -Wait -PassThru
        if ($proc.ExitCode -ne 0) {
            throw "OMNIX installer exited with code $($proc.ExitCode)."
        }
        Write-Host 'OMNIX installed. Open Excel, Word, or PowerPoint and look for the OMNIX tab.'
        Write-Host 'Future updates: use the Update badge inside OMNIX.'
    }
    finally {
        # Only ever recursively delete the GUID directory this
        # script created under the temp root.
        if ($tmp -and (Split-Path $tmp -Leaf) -like 'omnix-install-*') {
            Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
        }
    }
}
finally {
    $ErrorActionPreference = $omnixOldErrorAction
    [Net.ServicePointManager]::SecurityProtocol = $omnixOldProtocol
}
}
