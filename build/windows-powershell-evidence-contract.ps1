# Windows PowerShell 5.1 / cmd.exe encoding gate for every shipped script.
# These scripts run on consumer Office machines where powershell.exe 5.1 is
# the compatibility baseline: it decodes a BOM-less .ps1 as the active ANSI
# code page, and cmd.exe does the same for .bat (and chokes on a BOM).
# Rule: a BOM-less .ps1/.bat must be pure ASCII; a .bat must never carry a
# BOM; a .ps1 that needs non-ASCII text (Persian fixtures) must carry a
# UTF-8 BOM so 5.1 decodes it correctly. Previously this gate covered only
# 12 evidence scripts and 18 other BOM-less scripts carried em dashes.

[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$files = @(
    Get-ChildItem -LiteralPath (Join-Path $root 'build') -File |
        Where-Object { $_.Extension -in @('.ps1', '.bat') }
    Get-ChildItem -LiteralPath (Join-Path $root 'tools') -File |
        Where-Object { $_.Extension -in @('.ps1', '.bat') }
) | Sort-Object FullName -Unique

$failures = @()
foreach ($file in $files) {
    $relative = $file.FullName.Substring($root.Length + 1)
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $nonAscii = @($bytes | Where-Object { $_ -gt 127 }).Count

    if ($file.Extension -eq '.bat' -and $hasBom) {
        $failures += "$relative carries a UTF-8 BOM; cmd.exe cannot parse a BOM .bat file."
    }
    if (-not $hasBom -and $nonAscii -gt 0) {
        $failures += "$relative contains $nonAscii non-ASCII byte(s) without a UTF-8 BOM; Windows PowerShell 5.1 / cmd.exe would misdecode it as ANSI. Use ASCII punctuation or add a BOM (.ps1 only)."
    }

    if ($file.Extension -eq '.ps1') {
        $tokens = $null
        $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors)
        foreach ($parseError in @($errors)) {
            $failures += "$relative parser error: $($parseError.Message)"
        }
    }
}

if ($failures.Count -gt 0) {
    Write-Host 'WINDOWS-POWERSHELL-EVIDENCE-CONTRACT-001: FAIL' -ForegroundColor Red
    foreach ($failure in $failures) { Write-Host " - $failure" -ForegroundColor Red }
    exit 1
}

Write-Host 'WINDOWS-POWERSHELL-EVIDENCE-CONTRACT-001: PASS'
Write-Host "All $($files.Count) build/tools scripts parse and are encoding-safe for Windows PowerShell 5.1 / cmd.exe."
exit 0
