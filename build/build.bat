@echo off
REM ============================================================================
REM build.bat -- local Windows build (no CI needed).
REM Produces: bin outputs + installer/payload + installer/Output/OMNIX-Setup-0.2-Lite.exe
REM (Lite downloads the Microsoft VSTO Runtime at install time only if missing.
REM  For the Offline variant, put vstor_redist.exe in installer\payload and run
REM  ISCC /DOfflineBundle installer\installer.iss -- see docs\SIZE-AUDIT.md.)
REM Requirements: Visual Studio 2022 with ".NET desktop development" + "Office
REM development" workloads (build\ensure-vsto-sdk.ps1 verifies this for you).
REM Run from a normal command prompt. The signed build itself runs through
REM build\build-with-fallbacks.ps1, which creates the validated
REM build\compiled-payload handoff that build\package.ps1 requires; building
REM the solution directly here would package a stale handoff (or fail).
REM ============================================================================
setlocal enabledelayedexpansion
cd /d "%~dp0.."
echo === OMNIX local build ===

REM ---- 1) verify VSTO SDK / install if missing ----
powershell -NoProfile -ExecutionPolicy Bypass -File build\ensure-vsto-sdk.ps1
if errorlevel 1 (
    echo ERROR: VSTO SDK could not be prepared. See messages above.
    exit /b 1
)

REM ---- 2) signing certificate (temporary self-signed) ----
powershell -NoProfile -ExecutionPolicy Bypass -File build\create-signing-cert.ps1
if errorlevel 1 (
    echo ERROR: signing certificate could not be created. See messages above.
    exit /b 1
)
set THUMB=
for /f "usebackq" %%t in ("build\cert\thumbprint.txt") do set THUMB=%%t
if "%THUMB%"=="" (
    echo ERROR: build\cert\thumbprint.txt is empty; cannot sign VSTO manifests.
    exit /b 1
)
echo Signing thumbprint: %THUMB%

REM ---- 3) NuGet restore (download is signature-verified before use) ----
if not exist "build\nuget.exe" (
    echo Downloading nuget.exe...
    powershell -NoProfile -Command "[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12; Invoke-WebRequest 'https://dist.nuget.org/win-x86-commandline/latest/nuget.exe' -OutFile 'build\nuget.exe'"
    if errorlevel 1 (
        echo ERROR: nuget.exe download failed.
        exit /b 1
    )
)
REM Verify unconditionally: a pre-existing (planted/extracted)
REM build\nuget.exe previously went straight to restore unverified,
REM and the subject match was unanchored ("...Corporation Ltd").
powershell -NoProfile -Command "$s=Get-AuthenticodeSignature 'build\nuget.exe'; if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') { exit 1 }"
if errorlevel 1 (
    echo ERROR: build\nuget.exe failed Microsoft signature verification; refusing to execute it.
    exit /b 1
)
"build\nuget.exe" restore OMNIX.sln
if errorlevel 1 exit /b 1

REM ---- 4) signed build + validated compiled-payload handoff ----
set SOLUTION=OMNIX.sln
set CONFIGURATION=Release
powershell -NoProfile -ExecutionPolicy Bypass -File build\build-with-fallbacks.ps1 %THUMB%
if errorlevel 1 (
    echo BUILD FAILED -- see build_output_s*.txt and build\logs\*.binlog.
    exit /b 1
)
echo Build OK.

REM ---- 5) stage payload + compile the installer ----
powershell -NoProfile -ExecutionPolicy Bypass -File build\package.ps1
if errorlevel 1 exit /b 1

set ISCC="C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if not exist %ISCC% (
    echo ERROR: Inno Setup 6 not found; payload is staged but no installer exe was produced.
    echo Install it from https://jrsoftware.org/isdl.php and re-run to get the single exe.
    exit /b 1
)
REM Delete any stale installer first: ISCC success + a pre-existing
REM exe must never let an old unsigned artifact pass as this build.
if exist "installer\Output\OMNIX-Setup-0.2-Lite.exe" del /q "installer\Output\OMNIX-Setup-0.2-Lite.exe"
%ISCC% /DMyAppVersion=0.2 installer\installer.iss
if errorlevel 1 exit /b 1
if not exist "installer\Output\OMNIX-Setup-0.2-Lite.exe" (
    echo ERROR: ISCC reported success but installer\Output\OMNIX-Setup-0.2-Lite.exe is missing.
    exit /b 1
)

echo.
echo === DONE: installer\Output\OMNIX-Setup-0.2-Lite.exe ===
echo Run it, open Excel/Word/PowerPoint and look for the OMNIX tab.
endlocal
