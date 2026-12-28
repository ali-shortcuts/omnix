$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
# Bounded child runs: Start-Process -Wait / a bare & call hangs to the
# 60-minute job timeout if ISCC or the silent installer stalls (e.g. a
# modal prompt despite /SUPPRESSMSGBOXES); fail named in 120s instead.
function Invoke-Bounded([string]$File, [string[]]$Arguments, [string]$What) {
    # ProcessStartInfo + captured output + no-arg WaitForExit: the old
    # Start-Process form could return a $null ExitCode under Windows
    # PowerShell 5.1 (handle never cached before exit), and $null -ne 0
    # falsely fails a successful ISCC/installer run (PR209 c5d45a2 class).
    $quoted = @($Arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '(\\+)"', '$1$1\"') + '"' } else { $_ } })
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $File
    $info.Arguments = $quoted -join ' '
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $proc = New-Object Diagnostics.Process
    $proc.StartInfo = $info
    [void]$proc.Start()
    $outRead = $proc.StandardOutput.ReadToEndAsync()
    $errRead = $proc.StandardError.ReadToEndAsync()
    if (-not $proc.WaitForExit(120000)) {
        try { $proc.Kill() } catch { }
        throw "$What exceeded 120 seconds and was stopped."
    }
    $proc.WaitForExit()
    if ($outRead.Result) { Write-Host $outRead.Result }
    if ($errRead.Result) { Write-Host $errRead.Result }
    if ($null -eq $proc.ExitCode) { throw "$What exit code unavailable (process handle lost)." }
    return $proc.ExitCode
}
$root=Split-Path -Parent $PSScriptRoot
$folder=Join-Path $root 'build\artifact\runtime-policy-test'
New-Item -ItemType Directory -Force $folder | Out-Null
$policy=Join-Path $root 'installer\runtime-policy.iss'
# ui1007d27: relative/root-relative env ProgramFiles(x86)
# executed a planted ISCC.exe in the cwd; fully-qualified only.
if (${env:ProgramFiles(x86)} -notmatch '^[A-Za-z]:[\\/]|^\\\\') { throw 'ProgramFiles(x86) is not fully qualified; refusing to run ISCC.exe from it.' }
$iscc=Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
$source=@"
[Setup]
AppName=OMNIX Runtime Policy Test
AppVersion=1
DefaultDirName={tmp}\OMNIX-Runtime-Policy
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
OutputDir=$folder
OutputBaseFilename=runtime-policy-test
[Code]
#include "$policy"
procedure Check(const Code: Integer; const Verified, Retried: Boolean; const Expected: Integer);
begin
  if RuntimeDecision(Code, Verified, Retried) <> Expected then
    RaiseException('Runtime prerequisite decision regression');
end;
function InitializeSetup(): Boolean;
begin
  Check(0, True, False, 0);
  Check(0, True, True, 0);
  Check(3010, True, False, 1);
  Check(3010, False, True, 1);
  Check(0, False, False, 4);
  Check(0, False, True, 2);
  Check(1603, False, False, 3);
  Check(1603, True, True, 3);
  Result := True;
end;
"@
$iss=Join-Path $folder 'test.iss';$source | Set-Content -LiteralPath $iss -Encoding UTF8
if((Invoke-Bounded $iscc @('/Q',$iss) 'Runtime policy ISCC compile') -ne 0){throw 'Could not compile the actual installer runtime decision logic.'}
$runExit=Invoke-Bounded (Join-Path $folder 'runtime-policy-test.exe') @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') 'Runtime policy regression'
if($runExit -ne 0){throw "Runtime policy regression failed: $runExit"}
@{TestId='VSTO-RUNTIME-POLICY-001';Cases=8;OverallPass=$true;RealOfficeTested=$false} | ConvertTo-Json | Set-Content (Join-Path $root 'build\artifact\runtime-policy-acceptance.json')
Write-Host 'PASS: eight cases executed from the production Inno runtime decision function.'
