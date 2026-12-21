@echo off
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
echo Path: %LOCALAPPDATA%\Programs\OMNIX
if exist "%LOCALAPPDATA%\Programs\OMNIX" (
    dir /b "%LOCALAPPDATA%\Programs\OMNIX"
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
    reg query "HKCU\Software\Microsoft\Office\%%H\Addins\OMNIX" 2>nul
    if errorlevel 1 echo    ^>^>^> KEY NOT FOUND for %%H.
)
echo.

echo --- 3) Registry: legacy/duplicate versioned keys (should be absent) ---
for %%V in (16.0 15.0) do for %%H in (Excel Word PowerPoint) do (
    reg query "HKCU\Software\Microsoft\Office\%%V\%%H\Addins\OMNIX" >nul 2>nul
    if not errorlevel 1 echo    ^>^>^> LEGACY KEY PRESENT: Office\%%V\%%H\Addins\OMNIX
)
echo    (no LEGACY lines above = clean)
echo.

echo --- 4) Registry: Resiliency\DisabledItems per host/version (raw) ---
for %%V in (16.0 15.0) do for %%H in (Excel Word PowerPoint) do (
    reg query "HKCU\Software\Microsoft\Office\%%V\%%H\Resiliency\DisabledItems" >nul 2>nul
    if not errorlevel 1 (
        echo [Office %%V %%H DisabledItems]
        reg query "HKCU\Software\Microsoft\Office\%%V\%%H\Resiliency\DisabledItems" 2>nul
    )
)
echo    (nothing above = no disabled items recorded)
echo.

echo --- 5) VSTO Runtime x64 installed? ---
reg query "HKLM\SOFTWARE\Microsoft\VSTO Runtime Setup\v4R" /v Version 2>nul
if errorlevel 1 echo    ^>^>^> NOT FOUND (x64 view).
echo.

echo --- 6) OMNIX logs folder ---
echo Path: %LOCALAPPDATA%\OMNIX\logs
if exist "%LOCALAPPDATA%\OMNIX\logs" (
    dir /b "%LOCALAPPDATA%\OMNIX\logs"
    echo.
    echo --- pre-managed-evidence.json (Setup outcome before managed code) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\pre-managed-evidence.json" (
        type "%LOCALAPPDATA%\OMNIX\logs\pre-managed-evidence.json"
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
        type "%LOCALAPPDATA%\OMNIX\logs\install-debug.log"
    ) else (
        echo    ^>^>^> install-debug.log NOT FOUND.
    )
    echo.
    echo --- startup-debug.log (full content) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\startup-debug.log" (
        type "%LOCALAPPDATA%\OMNIX\logs\startup-debug.log"
    ) else (
        echo    ^>^>^> startup-debug.log NOT FOUND -- Excel never even attempted to load OMNIX.
    )
    echo.
    echo --- post-install-verify.log (automatic COM check done by Setup itself) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\post-install-verify.log" (
        type "%LOCALAPPDATA%\OMNIX\logs\post-install-verify.log"
    ) else (
        echo    ^>^>^> post-install-verify.log NOT FOUND -- this OMNIX version predates this check, or install failed before ssPostInstall.
    )
    echo.
    echo --- runtime-journey.log (human-readable prompt/provider/tool timeline) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\runtime-journey.log" (
        powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\OMNIX\logs\runtime-journey.log -Tail 200"
    ) else (
        echo    ^>^>^> runtime-journey.log NOT FOUND -- run at least one OMNIX request first.
    )
    echo.
    echo --- runtime-events.jsonl (structured machine-readable runtime events) ---
    if exist "%LOCALAPPDATA%\OMNIX\logs\runtime-events.jsonl" (
        echo Path: %LOCALAPPDATA%\OMNIX\logs\runtime-events.jsonl
        powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-Content -LiteralPath $env:LOCALAPPDATA\OMNIX\logs\runtime-events.jsonl -Tail 80"
    ) else (
        echo    ^>^>^> runtime-events.jsonl NOT FOUND -- run at least one OMNIX request first.
    )
) else (
    echo    ^>^>^> LOGS FOLDER DOES NOT EXIST AT ALL.
)
echo.

echo --- 7) Office processes running? ---
for %%E in (excel.exe winword.exe powerpnt.exe) do (
    tasklist /fi "imagename eq %%E" | find /i "%%E" >nul
    if errorlevel 1 (echo    %%E is NOT running.) else (echo    %%E IS running right now.)
)
echo.

echo ============================================================
echo   DONE. Please screenshot this entire window (scroll up
echo   first if some lines are missing) and send it back.
echo ============================================================
pause
