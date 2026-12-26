@echo off
rem UTF-8 console: logs are UTF-8 and Persian lines mojibaked
rem under the OEM codepage even when decoded correctly.
chcp 65001 >nul
setlocal enabledelayedexpansion
title OMNIX Diagnose
color 0A
echo ============================================================
echo   OMNIX DIAGNOSE - one-click full status check
echo   Just read what appears below, or screenshot this whole
echo   window (scroll up if needed) and send it back.
echo ============================================================
echo.

echo --- 1) Install folder contents ---
rem Ships in {app}: diagnose THIS folder (custom /DIR installs too).
echo Path: %~dp0
if exist "%~dp0OMNIX.Core.dll" (
    dir /b "%~dp0"
) else (
    echo    ^>^>^> FOLDER DOES NOT EXIST -- OMNIX was never installed here.
)
echo.

rem Canonical VSTO discovery is Office\<Host>\Addins\OMNIX (NOT Office\16.0\...).
rem The old version of this tool queried the versioned path and reported
rem KEY NOT FOUND for every correct install.
echo --- 2) Registry: canonical OMNIX registration (all hosts) ---
for %%H in (Excel Word PowerPoint) do (
    echo [%%H] HKCU\Software\Microsoft\Office\%%H\Addins\OMNIX
    "%SystemRoot%\System32\reg.exe" query "HKCU\Software\Microsoft\Office\%%H\Addins\OMNIX" 2>nul
    if errorlevel 1 echo    ^>^>^> KEY NOT FOUND for %%H.
)
echo.

echo --- 3) Registry: legacy/duplicate versioned keys (should be absent) ---
for %%V in (16.0 15.0) do for %%H in (Excel Word PowerPoint) do (
    "%SystemRoot%\System32\reg.exe" query "HKCU\Software\Microsoft\Office\%%V\%%H\Addins\OMNIX" >nul 2>nul
    if not errorlevel 1 echo    ^>^>^> LEGACY KEY PRESENT: Office\%%V\%%H\Addins\OMNIX
)
echo    (no LEGACY lines above = clean)
echo.

echo --- 4) Registry: Resiliency\DisabledItems per host/version (raw) ---
for %%V in (16.0 15.0) do for %%H in (Excel Word PowerPoint) do (
    "%SystemRoot%\System32\reg.exe" query "HKCU\Software\Microsoft\Office\%%V\%%H\Resiliency\DisabledItems" >nul 2>nul
    if not errorlevel 1 (
        echo [Office %%V %%H DisabledItems]
        "%SystemRoot%\System32\reg.exe" query "HKCU\Software\Microsoft\Office\%%V\%%H\Resiliency\DisabledItems" 2>nul
    )
)
echo    (nothing above = no disabled items recorded)
echo.

echo --- 5) VSTO Runtime installed? ---
"%SystemRoot%\System32\reg.exe" query "HKLM\SOFTWARE\Microsoft\VSTO Runtime Setup\v4R" /v Version 2>nul
if errorlevel 1 "%SystemRoot%\System32\reg.exe" query "HKLM\SOFTWARE\Microsoft\VSTO Runtime Setup\v4" /v Version 2>nul
if errorlevel 1 "%SystemRoot%\System32\reg.exe" query "HKLM\SOFTWARE\WOW6432Node\Microsoft\VSTO Runtime Setup\v4R" /v Version 2>nul
if errorlevel 1 echo    ^>^>^> NOT FOUND (v4R/v4/WOW6432Node views).
echo.

echo --- 6) OMNIX logs folder ---
echo Path: %LOCALAPPDATA%\OMNIX\logs
if exist "%LOCALAPPDATA%\OMNIX\logs" (
    dir /b "%LOCALAPPDATA%\OMNIX\logs"
    echo.
    echo --- pre-managed-evidence.json (Setup outcome before managed code) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\pre-managed-evidence.json" (
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\OMNIX\logs\pre-managed-evidence.json -Encoding UTF8"
    ) else (
        echo    ^>^>^> pre-managed-evidence.json NOT FOUND - Setup predates it or never reached ssInstall.
    )
    echo.
    echo --- omnix-bugs.json (send this file complete for support) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json" (
        echo    PRESENT: %LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json
    ) else (
        echo    ^>^>^> omnix-bugs.json NOT FOUND.
    )
    echo.
    echo --- install-debug.log (full content) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\install-debug.log" (
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\OMNIX\logs\install-debug.log -Encoding UTF8"
    ) else (
        echo    ^>^>^> install-debug.log NOT FOUND.
    )
    echo.
    echo --- startup-debug.log (full content) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\startup-debug.log" (
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\OMNIX\logs\startup-debug.log -Encoding UTF8"
    ) else (
        echo    ^>^>^> startup-debug.log NOT FOUND -- Excel never even attempted to load OMNIX.
    )
    echo.
    echo --- post-install-verify.log (automatic COM check done by Setup itself) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\post-install-verify.log" (
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\OMNIX\logs\post-install-verify.log -Encoding UTF8"
    ) else (
        echo    ^>^>^> post-install-verify.log NOT FOUND -- this OMNIX version predates this check, or install failed before ssPostInstall.
    )
    echo.
    rem -Encoding UTF8: logs are UTF-8 without BOM; PS 5.1 Get-Content
    rem defaults to the ANSI codepage and Persian lines became mojibake.
    echo --- runtime-journey.log (human-readable prompt/provider/tool timeline) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\runtime-journey.log" (
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\OMNIX\logs\runtime-journey.log -Tail 200 -Encoding UTF8"
    ) else (
        echo    ^>^>^> runtime-journey.log NOT FOUND -- run at least one OMNIX request first.
    )
    echo.
    echo --- runtime-events.jsonl (structured machine-readable runtime events) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\runtime-events.jsonl" (
        echo Path: %LOCALAPPDATA%\OMNIX\logs\runtime-events.jsonl
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\OMNIX\logs\runtime-events.jsonl -Tail 80 -Encoding UTF8"
    ) else (
        echo    ^>^>^> runtime-events.jsonl NOT FOUND -- run at least one OMNIX request first.
    )
) else (
    echo    ^>^>^> LOGS FOLDER DOES NOT EXIST AT ALL.
)
echo.

echo --- 7) Office processes running? ---
for %%E in (excel.exe winword.exe powerpnt.exe) do (
    rem Health-probe first: tasklist failure piped empty stdout
    rem to find, whose exit 1 read as NOT running (fail-open).
    "%SystemRoot%\System32\tasklist.exe" /fi "imagename eq %%E" >nul 2>nul
    if errorlevel 1 (
        echo    %%E UNKNOWN -- tasklist failed.
    ) else (
        "%SystemRoot%\System32\tasklist.exe" /fi "imagename eq %%E" | "%SystemRoot%\System32\find.exe" /i "%%E" >nul
        if errorlevel 1 (echo    %%E is NOT running.) else (echo    %%E IS running right now.)
    )
)
echo.

echo ============================================================
echo   DONE. Please screenshot this entire window (scroll up
echo   first if some lines are missing) and send it back.
echo ============================================================
pause
