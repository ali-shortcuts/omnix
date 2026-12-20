; ============================================================================
; OMNIX — per-user native Office installer
;
; Microsoft-documented VSTO discovery path used by this installer:
;   HKCU\Software\Microsoft\Office\<Application>\Addins\OMNIX
;
; IMPORTANT:
;   * Do NOT put VSTO registration under Office\16.0\... or Office\15.0\...
;   * Hard gate (Lite + Offline): Windows 10/11 build >= 10240 and
;     Office 2013+ with positive version evidence; older Office found
;     side-by-side only warns and is never registered.
;   * Detect actual Excel/Word/PowerPoint executables before registration.
;   * Register only OMNIX-owned keys.
;   * Never clear Office Resiliency/DisabledItems/CrashingAddinList.
;   * Never change Trust Center or bypass Office policy.
; ============================================================================

#define MyAppName "OMNIX"
#ifndef MyAppVersion
  #define MyAppVersion "0.1"
#endif
#define MyAppPublisher "Mr Ali"

; Two variants from this one script (see docs/SIZE-AUDIT.md):
;   Lite    (default)        OMNIX-Setup-<ver>-Lite.exe
;           No bundled VSTO Runtime. Only if the runtime check fails does
;           Setup download vstor_redist.exe (~39.9 MB) from Microsoft,
;           after a consent prompt in non-silent installs.
;   Offline (/DOfflineBundle) OMNIX-Setup-<ver>-Offline.exe
;           Bundles payload\vstor_redist.exe; needs no network at install.
; CI pins the expected SHA-256 of the Microsoft download with
; /DVstoSha256=<hex> (computed from its signature-verified copy). When the
; define is empty, the downloaded file is still Authenticode-checked for a
; valid Microsoft signer before it is launched.
#ifndef VstoSha256
  #define VstoSha256 ""
#endif
#ifdef OfflineBundle
  #define VariantSuffix "-Offline"
#else
  #define VariantSuffix "-Lite"
#endif
; Same official Microsoft URL CI downloads the redistributable from.
#define VstoDownloadUrl "https://download.microsoft.com/download/8/6/4/8641e164-7796-4b34-81c7-30d24a5bd533/vstor_redist.exe"

[Setup]
AppId={{D5F28A04-617E-4C29-8F5D-A014E8C6B537}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\OMNIX
DisableDirPage=yes
DefaultGroupName=OMNIX
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=OMNIX-Setup-{#MyAppVersion}{#VariantSuffix}
SetupIconFile=..\build\omni.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=no
UninstallDisplayIcon={app}\OMNIX.Excel.dll
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

; Compatibility-gate messages. The installer UI language stays English
; (existing setup), so each message carries a short English line and a
; short Persian line — whichever the user reads, the requirement is clear.
[CustomMessages]
english.CompatWindowsTooOld=OMNIX requires Windows 10 or 11 (build 10240 or newer). Setup will exit.%nOMNIX به Windows 10 یا 11 (بیلد 10240 یا جدیدتر) نیاز دارد. نصب متوقف می‌شود.
english.CompatOfficeTooOld=OMNIX requires Office 2013 or newer. An older Office was detected, so Setup will exit.%nOMNIX به Office 2013 یا جدیدتر نیاز دارد. نسخه قدیمی Office یافت شد، پس نصب متوقف می‌شود.
english.CompatOfficeNotFound=OMNIX requires Office 2013 or newer (Excel, Word or PowerPoint).%nOMNIX به Office 2013 یا جدیدتر (Excel، Word یا PowerPoint) نیاز دارد.
english.CompatOlderOfficeWarning=An older Office (before 2013) was also detected. OMNIX will be registered only for Office 2013 or newer.%nیک نسخه قدیمی Office (پیش از 2013) هم یافت شد. OMNIX فقط برای Office 2013 یا جدیدتر ثبت می‌شود.

[Files]
Source: "payload\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion; Excludes: "vstor_redist.exe"
#ifdef OfflineBundle
  #if !FileExists(AddBackslash(SourcePath) + "payload\vstor_redist.exe")
    #error OfflineBundle requires payload\vstor_redist.exe (download it from Microsoft first); refusing to build a mislabelled Offline installer.
  #endif
; vstor_redist.exe is already a compressed Microsoft package; recompressing it
; gains ~nothing and only slows compilation, so store it as-is.
Source: "payload\vstor_redist.exe"; DestDir: "{tmp}"; Flags: dontcopy nocompression
#endif

[Icons]
Name: "{group}\Rescan Office Integration"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -File ""{app}\office-registration-maintenance.ps1"" -InstallDir ""{app}"""; WorkingDir: "{app}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
const
  CanonicalRegAddinsFmt = 'Software\Microsoft\Office\%0:s\Addins\OMNIX';
  LegacyRegAddinsFmt    = 'Software\Microsoft\Office\%0:s\%1:s\Addins\OMNIX';
  TrustedPubStore       = 'TrustedPublisher';
  RootStore             = 'Root';
  MaintenanceTaskName   = 'OMNIX Office Registration Maintenance';

var
  HostList: TStringList;
  OlderHostList: TStringList;
  HighestOfficeMajor: Integer;
  OlderOfficeDetected: Boolean;
  WindowsBuildDetected: Integer;
  InstallVerificationFailed: Boolean;
  VstoRestartNeeded: Boolean;
  MaintenanceTaskInstalled: Boolean;

#include "runtime-policy.iss"

{ --- Bug monitor: structured installer events -------------------------
  Every InstallLog line is also appended as one JSON object to
  %LOCALAPPDATA%\OMNIX\logs\install-events.jsonl, and omnix-bugs.json is
  created (never overwritten) so a sendable bug file exists even when the
  add-in never loads far enough to show its pane. The add-in/export merges
  and redacts these events; no API keys or document content exist here. }
function BugJsonEscape(const S: String): String;
var I: Integer; C: Char;
begin
  Result := '';
  for I := 1 to Length(S) do
  begin
    C := S[I];
    if C = '"' then Result := Result + '\"'
    else if C = '\' then Result := Result + '\\'
    else if C = #13 then Result := Result + '\r'
    else if C = #10 then Result := Result + '\n'
    else if C = #9 then Result := Result + '\t'
    else if Ord(C) < 32 then Result := Result + ' '
    else Result := Result + C;
  end;
end;

function BugSeverity(const Line: String): String;
var U: String;
begin
  U := Uppercase(Line);
  if (Pos('FATAL', U) > 0) then Result := 'fatal'
  else if (Pos('ERROR', U) > 0) or (Pos('FAIL', U) > 0) or
          (Pos('BLOCK', U) > 0) then Result := 'error'
  else if (Pos('WARNING', U) > 0) or (Pos('WARN', U) > 0) or
          (Pos('SKIPPED', U) > 0) then Result := 'warning'
  else Result := 'info';
end;

procedure EnsureBugMonitorFile(const LogDir: String);
var BugFile: String;
begin
  try
    BugFile := LogDir + '\omnix-bugs.json';
    if not FileExists(BugFile) then
      SaveStringToFile(BugFile,
        '{' + #13#10 +
        '  "schema": 1,' + #13#10 +
        '  "kind": "omnix-bug-monitor",' + #13#10 +
        '  "app": "OMNIX",' + #13#10 +
        '  "appVersion": "v{#MyAppVersion}",' + #13#10 +
        '  "createdUtc": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss', '-', ':') + '",' + #13#10 +
        '  "updatedUtc": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss', '-', ':') + '",' + #13#10 +
        '  "bugFile": "%LOCALAPPDATA%\\OMNIX\\logs\\omnix-bugs.json",' + #13#10 +
        '  "privacy": "Redacted. No API keys, prompts or document content intentionally stored.",' + #13#10 +
        '  "environment": {},' + #13#10 +
        '  "droppedEvents": 0,' + #13#10 +
        '  "summary": {"eventCount": 1},' + #13#10 +
        '  "events": [{' + #13#10 +
        '    "tsUtc": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss', '-', ':') + '",' + #13#10 +
        '    "severity": "info", "category": "install",' + #13#10 +
        '    "operation": "installer_started",' + #13#10 +
        '    "message": "OMNIX installer started; full installer events are in install-events.jsonl and merged into the About bug report."' + #13#10 +
        '  }]' + #13#10 +
        '}' + #13#10, False);
  except
  end;
end;

procedure InstallBugEvent(const Line: String);
var LogDir: String;
begin
  try
    LogDir := ExpandConstant('{localappdata}') + '\OMNIX\logs';
    ForceDirectories(LogDir);
    EnsureBugMonitorFile(LogDir);
    SaveStringToFile(LogDir + '\install-events.jsonl',
      '{"tsUtc":"' + GetDateTimeString('yyyy-mm-dd hh:nn:ss', '-', ':') +
      '","severity":"' + BugSeverity(Line) +
      '","category":"install","operation":"installer","host":"","message":"' +
      BugJsonEscape(Line) + '"}' + #13#10, True);
  except
  end;
end;

procedure InstallLog(const Line: String);
var
  LogDir, Full: String;
begin
  try
    LogDir := ExpandConstant('{localappdata}') + '\OMNIX\logs';
    ForceDirectories(LogDir);
    Full := LogDir + '\install-debug.log';
    SaveStringToFile(Full, GetDateTimeString('yyyy-mm-dd hh:nn:ss', '-', ':') + '  ' + Line + #13#10, True);
  except
  end;
  InstallBugEvent(Line);
end;

{ Stage markers: written to install-debug.log like every InstallLog line.
  The ::warning:: prefix also surfaces them as GitHub Actions annotations
  when CI prints the debug log, which pinpoints the last stage reached
  before a hard Setup crash (step logs/artifacts are not always readable). }
procedure InstallStage(const Stage: String);
var LogDir: String;
begin
  { No timestamp prefix: workflow commands only parse at line start. }
  try
    LogDir := ExpandConstant('{localappdata}') + '\OMNIX\logs';
    ForceDirectories(LogDir);
    SaveStringToFile(LogDir + '\install-debug.log',
      '::warning title=OMNIX setup stage::' + Stage + #13#10, True);
  except
  end;
  InstallBugEvent('STAGE: ' + Stage);
end;

procedure LogHelperOutput(const S: String; const Error, FirstLine: Boolean);
begin
  InstallLog('HELPER_OUTPUT: ' + S);
end;

function RunSetupPowerShell(const Params: String; var ResultCode: Integer): Boolean;
begin
  Result := False;
  ResultCode := -1;
  InstallLog('HELPER_START: ' + Params);
  try
    { RemoteSigned applies to this child process only. Group Policy retains precedence. }
    Result := ExecAndLogOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-ExecutionPolicy RemoteSigned ' + Params, '', SW_SHOWNORMAL,
      ewWaitUntilTerminated, ResultCode, @LogHelperOutput);
  except
    InstallLog('HELPER_LAUNCH_ERROR: ' + GetExceptionMessage);
  end;
  InstallLog('HELPER_EXIT: ' + IntToStr(ResultCode));
end;

function B2S(B: Boolean): String;
begin
  if B then Result := 'yes' else Result := 'no';
end;

function HostExeName(const Host: String): String;
begin
  if CompareText(Host, 'Excel') = 0 then Result := 'EXCEL.EXE'
  else if CompareText(Host, 'Word') = 0 then Result := 'WINWORD.EXE'
  else if CompareText(Host, 'PowerPoint') = 0 then Result := 'POWERPNT.EXE'
  else Result := '';
end;

function HostsSummary(): String;
var I: Integer;
begin
  Result := '';
  if HostList = nil then exit;
  for I := 0 to HostList.Count - 1 do
  begin
    if I > 0 then Result := Result + ', ';
    Result := Result + HostList[I];
  end;
end;

function IsProcessRunning(const ImageName: String): Boolean;
var ResultCode: Integer;
begin
  Exec(ExpandConstant('{cmd}'),
       '/C tasklist /FI "IMAGENAME eq ' + ImageName + '" | find /I "' + ImageName + '" >nul',
       '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := (ResultCode = 0);
end;

{ --- Compatibility gate: Windows 10/11 + Office 2013+ (hard), older
      Office side-by-side only warns. Decision logic lives in
      runtime-policy.iss (CompatGateDecision) and is mirrored in C#
      (CompatibilityGate). A host counts as supported only with positive
      version evidence >= 15; an App Paths entry pointing at Office14
      (or an unknown custom folder) never registers. --- }

function RegistryAppPath(const Exe: String): String;
var P: String;
begin
  Result := '';
  if IsWin64 then
    if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\' + Exe, '', P) then
      if FileExists(RemoveQuotes(P)) then begin Result := RemoveQuotes(P); exit; end;
  if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\' + Exe, '', P) then
    if FileExists(RemoveQuotes(P)) then begin Result := RemoveQuotes(P); exit; end;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\App Paths\' + Exe, '', P) then
    if FileExists(RemoveQuotes(P)) then Result := RemoveQuotes(P);
end;

procedure NoteOfficeEvidence(const Major: Integer; var SupportedMajor, OlderMajor: Integer);
begin
  if Major >= 15 then
  begin
    if Major > SupportedMajor then SupportedMajor := Major;
  end
  else if Major > 0 then
  begin
    if Major > OlderMajor then OlderMajor := Major;
  end;
end;

procedure CheckOfficeFolder(const Root, Folder, Exe: String; const Major: Integer;
  var SupportedMajor, OlderMajor: Integer);
begin
  if FileExists(Root + '\Microsoft Office\' + Folder + '\' + Exe) then
    NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
end;

{ Collects version evidence for one host from App Paths, the standard
  OfficeNN folders (supported and older), MSI InstallRoot keys and, for a
  host executable in a custom folder, Click-to-Run VersionToReport. }
procedure DetectHostOffice(const Host: String; var SupportedMajor, OlderMajor: Integer);
var
  Exe, AppPath, P, Ver: String;
  I, Major: Integer;
begin
  SupportedMajor := 0;
  OlderMajor := 0;
  Exe := HostExeName(Host);
  if Exe = '' then exit;

  AppPath := RegistryAppPath(Exe);
  if AppPath <> '' then
    NoteOfficeEvidence(OfficeMajorFromPath(AppPath), SupportedMajor, OlderMajor);

  CheckOfficeFolder(ExpandConstant('{pf32}'), 'root\Office16', Exe, 16, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'Office16', Exe, 16, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'root\Office15', Exe, 15, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'Office15', Exe, 15, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'Office14', Exe, 14, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'Office12', Exe, 12, SupportedMajor, OlderMajor);
  if IsWin64 then
  begin
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'root\Office16', Exe, 16, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'Office16', Exe, 16, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'root\Office15', Exe, 15, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'Office15', Exe, 15, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'Office14', Exe, 14, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'Office12', Exe, 12, SupportedMajor, OlderMajor);
  end;

  { MSI installs in custom folders: versioned InstallRoot + host exe. }
  for I := 0 to 3 do
  begin
    if I = 0 then begin Ver := '16.0'; Major := 16; end
    else if I = 1 then begin Ver := '15.0'; Major := 15; end
    else if I = 2 then begin Ver := '14.0'; Major := 14; end
    else begin Ver := '12.0'; Major := 12; end;
    if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Office\' + Ver + '\Common\InstallRoot', 'Path', P) then
      if FileExists(AddBackslash(P) + Exe) then
        NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
    if IsWin64 then
      if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Office\' + Ver + '\Common\InstallRoot', 'Path', P) then
        if FileExists(AddBackslash(P) + Exe) then
          NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
  end;

  { Click-to-Run: only to version a host exe whose folder gave no evidence. }
  if (AppPath <> '') and (SupportedMajor = 0) and (OlderMajor = 0) then
  begin
    if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration', 'VersionToReport', P) then
      NoteOfficeEvidence(OfficeMajorFromVersion(P), SupportedMajor, OlderMajor);
    if (SupportedMajor = 0) and (OlderMajor = 0) and IsWin64 then
      if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration', 'VersionToReport', P) then
        NoteOfficeEvidence(OfficeMajorFromVersion(P), SupportedMajor, OlderMajor);
  end;
end;

{ Supported = positive Office 2013+ evidence for this host. }
function IsHostInstalled(const Host: String): Boolean;
var SupportedMajor, OlderMajor: Integer;
begin
  DetectHostOffice(Host, SupportedMajor, OlderMajor);
  Result := SupportedMajor >= 15;
end;

function OlderHostsSummary(): String;
var I: Integer;
begin
  Result := '';
  if OlderHostList = nil then exit;
  for I := 0 to OlderHostList.Count - 1 do
  begin
    if I > 0 then Result := Result + ', ';
    Result := Result + OlderHostList[I];
  end;
end;

function DetectWindowsBuild(): Integer;
var
  Version: TWindowsVersion;
  P: String;
begin
  GetWindowsVersionEx(Version);
  Result := Version.Build;
  if Result = 0 then
    if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber', P) then
      Result := StrToIntDef(P, 0);
end;

procedure DetectHosts();
var
  I, SupportedMajor, OlderMajor: Integer;
  Host: String;
begin
  if HostList <> nil then HostList.Free;
  HostList := TStringList.Create;
  if OlderHostList <> nil then OlderHostList.Free;
  OlderHostList := TStringList.Create;
  HighestOfficeMajor := 0;
  OlderOfficeDetected := False;
  WindowsBuildDetected := DetectWindowsBuild();
  for I := 0 to 2 do
  begin
    if I = 0 then Host := 'Excel' else if I = 1 then Host := 'Word' else Host := 'PowerPoint';
    DetectHostOffice(Host, SupportedMajor, OlderMajor);
    if SupportedMajor >= 15 then HostList.Add(Host);
    if OlderMajor > 0 then
    begin
      OlderHostList.Add(Host);
      OlderOfficeDetected := True;
    end;
    if SupportedMajor > HighestOfficeMajor then HighestOfficeMajor := SupportedMajor;
    if OlderMajor > HighestOfficeMajor then HighestOfficeMajor := OlderMajor;
    InstallLog('Office evidence [' + Host + '] supportedMajor=' + IntToStr(SupportedMajor) +
      ' olderMajor=' + IntToStr(OlderMajor));
  end;
  InstallLog('Detected supported Office hosts: ' + HostsSummary());
  InstallLog('Compatibility gate: windowsBuild=' + IntToStr(WindowsBuildDetected) +
    ' highestOfficeMajor=' + IntToStr(HighestOfficeMajor) +
    ' olderOffice=' + B2S(OlderOfficeDetected) + ' olderHosts=[' + OlderHostsSummary() + ']' +
    ' decision=' + IntToStr(CompatGateDecision(WindowsBuildDetected, HighestOfficeMajor, OlderOfficeDetected)));
end;

function CompatGateMessage(const Decision: Integer): String;
begin
  if Decision = 2 then Result := CustomMessage('CompatWindowsTooOld')
  else if Decision = 3 then Result := CustomMessage('CompatOfficeTooOld')
  else if Decision = 4 then
    { Keep the established first sentence: CI log checks match it. }
    { #13#10 must not start a line: Inno Setup preprocessing reads a
      line-initial # as a preprocessor directive and aborts. }
    Result := 'No supported desktop Excel, Word or PowerPoint installation was detected.' + #13#10 + CustomMessage('CompatOfficeNotFound')
  else Result := '';
end;

function RuntimeInView(const View: Integer; const KeyName: String): Boolean;
var Ver: String; Major: Integer;
begin
  Result := False;
  if not RegQueryStringValue(View, 'SOFTWARE\Microsoft\VSTO Runtime Setup\' + KeyName, 'Version', Ver) then exit;
  if Pos('.', Ver) = 0 then exit;
  Major := StrToIntDef(Copy(Ver, 1, Pos('.', Ver)-1), 0);
  if Major < 10 then exit;
  Result := True;
end;

function VstoRuntimeInstalled(): Boolean;
begin
  { Both Microsoft registration variants are valid; do not mistake v4 for missing runtime. }
  Result := RuntimeInView(HKLM32, 'v4R') or RuntimeInView(HKLM32, 'v4');
  if IsWin64 then Result := Result or RuntimeInView(HKLM64, 'v4R') or RuntimeInView(HKLM64, 'v4');
  InstallLog('VSTO Runtime present=' + B2S(Result));
  if Result then RegDeleteValue(HKCU, 'Software\OMNIX\Setup', 'RuntimeRecoveryRequested');
end;

{ --- VSTO Runtime acquisition (bundled for Offline, download for Lite) --- }

function OnVstoDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
  { Silent installs have no visible wizard; touching WizardForm controls
    from the download-progress callback is unnecessary and unsafe there.
    Progress is still bounded by the download itself and logged on exit. }
  if WizardSilent then exit;
  try
    if ProgressMax > 0 then
      WizardForm.StatusLabel.Caption :=
        'Downloading Microsoft VSTO Runtime... ' + IntToStr((Progress * 100) div ProgressMax) + '%';
  except
  end;
end;

{ Authenticode check via PowerShell: valid signature, Microsoft signer.
  Runs for every downloaded redistributable, pinned hash or not. }
function VerifyMicrosoftSignature(const FilePath: String): Boolean;
var
  EscapedPath, Params: String;
  ResultCode: Integer;
begin
  Result := False;
  EscapedPath := FilePath;
  StringChange(EscapedPath, '''', '''''');
  Params := '-NoProfile -NonInteractive -Command "$s = Get-AuthenticodeSignature -LiteralPath ''' +
    EscapedPath + '''; if ($s.Status -eq ''Valid'' -and $s.SignerCertificate.Subject -match ' +
    '''O=Microsoft Corporation'') { exit 0 } else { exit 1 }"';
  if Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Params, '',
       SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := (ResultCode = 0);
  InstallLog('VSTO download Authenticode Microsoft-signer check pass=' + B2S(Result));
end;

{ Resolves a local vstor_redist.exe to run, or returns False with a user-facing
  error. Called from PrepareToInstall, i.e. before any existing OMNIX
  installation is touched, so every failure here preserves it. }
function AcquireVstoRedist(var VstoExe, ErrorMessage: String): Boolean;
var
  DownloadedBytes: Int64;
begin
  Result := False;
  ErrorMessage := '';
  VstoExe := ExpandConstant('{tmp}') + '\vstor_redist.exe';
#ifdef OfflineBundle
  try ExtractTemporaryFile('vstor_redist.exe'); except end;
  if not FileExists(VstoExe) then
  begin
    ErrorMessage := 'The bundled Microsoft VSTO Runtime is missing. Download a complete OMNIX installer.';
    exit;
  end;
  Result := True;
#else
  if not WizardSilent then
    if MsgBox('Microsoft VSTO Runtime is not installed.' + #13#10#13#10 +
         'Download it now from Microsoft (about 39.9 MB)?' + #13#10 +
         'Choose No to cancel and use the Offline installer instead, which needs no download.',
         mbConfirmation, MB_YESNO) <> IDYES then
    begin
      ErrorMessage := 'Microsoft VSTO Runtime is required but the download was declined. ' +
        'Run OMNIX-Setup-{#MyAppVersion}-Offline.exe instead (no download needed), ' +
        'or install the runtime from Microsoft, then retry. The existing OMNIX installation was preserved.';
      exit;
    end;
  InstallLog('VSTO Runtime download starting (SHA-256 pinned=' +
    B2S('{#VstoSha256}' <> '') + '): {#VstoDownloadUrl}');
  try
    { Raises on network failure or SHA-256 mismatch (when a hash is pinned). }
    DownloadedBytes := DownloadTemporaryFile('{#VstoDownloadUrl}', 'vstor_redist.exe',
      '{#VstoSha256}', @OnVstoDownloadProgress);
  except
    InstallLog('VSTO_DOWNLOAD_ERROR: ' + GetExceptionMessage);
    ErrorMessage := 'Microsoft VSTO Runtime could not be downloaded from Microsoft. ' +
      'Check the Internet connection and retry, or run OMNIX-Setup-{#MyAppVersion}-Offline.exe ' +
      'instead (no download needed). The existing OMNIX installation was preserved.';
    exit;
  end;
  InstallLog('VSTO Runtime downloaded: ' + IntToStr(DownloadedBytes) + ' bytes.');
  if (DownloadedBytes <= 0) or (not FileExists(VstoExe)) then
  begin
    ErrorMessage := 'Microsoft VSTO Runtime download did not produce a usable file. ' +
      'Run OMNIX-Setup-{#MyAppVersion}-Offline.exe instead (no download needed). ' +
      'The existing OMNIX installation was preserved.';
    exit;
  end;
  if not VerifyMicrosoftSignature(VstoExe) then
  begin
    ErrorMessage := 'The downloaded Microsoft VSTO Runtime failed signature verification and was not run. ' +
      'Run OMNIX-Setup-{#MyAppVersion}-Offline.exe instead (no download needed). ' +
      'The existing OMNIX installation was preserved.';
    exit;
  end;
  Result := True;
#endif
end;

procedure PreserveOfficeResiliencyState();
begin
  InstallLog('Office Resiliency state preserved unchanged.');
end;

procedure RemoveHostRegistration(const Host: String);
var Key: String;
begin
  Key := Format(CanonicalRegAddinsFmt, [Host]);
  if RegKeyExists(HKCU, Key) then
  begin
    RegDeleteKeyIncludingSubkeys(HKCU, Key);
    InstallLog('Removed canonical OMNIX key: HKCU\' + Key);
  end;

  Key := Format(LegacyRegAddinsFmt, ['16.0', Host]);
  if RegKeyExists(HKCU, Key) then RegDeleteKeyIncludingSubkeys(HKCU, Key);
  Key := Format(LegacyRegAddinsFmt, ['15.0', Host]);
  if RegKeyExists(HKCU, Key) then RegDeleteKeyIncludingSubkeys(HKCU, Key);
end;

{ Canonical manifest URI. Percent-encode the characters that would
  otherwise corrupt the URI or disagree with the maintenance script's
  System.Uri form: a profile folder with a space (common) must produce
  %20 here, or office-registration-maintenance.ps1 sees a mismatch,
  rewrites the value, and uninstall then fails to recognise its own
  registration. '%' is encoded first so existing escapes are not
  double-processed. Non-ASCII folders stay literal here; the
  maintenance script compares unescaped equivalence for those. }
function ManifestUri(const Host: String): String;
var P: String;
begin
  P := ExpandConstant('{app}') + '\OMNIX.' + Host + '.vsto';
  StringChange(P, '\', '/');
  StringChange(P, '%', '%25');
  StringChange(P, ' ', '%20');
  StringChange(P, '#', '%23');
  Result := 'file:///' + P + '|vstolocal';
end;

procedure RemoveOwnedRegistration(const Key, Host: String);
var Actual, Expected, LegacyExpected: String;
begin
  Expected := ManifestUri(Host);
  { Pre-encoding installers (and only they) wrote the raw path, so a
    profile folder containing a space produced a literal-space URI.
    Accept that legacy form too, or uninstall would strand the key. }
  LegacyExpected := ExpandConstant('{app}') + '\OMNIX.' + Host + '.vsto';
  StringChange(LegacyExpected, '\', '/');
  LegacyExpected := 'file:///' + LegacyExpected + '|vstolocal';
  if RegQueryStringValue(HKCU, Key, 'Manifest', Actual) then
    if (CompareText(Actual, Expected) = 0) or
       (CompareText(Actual, LegacyExpected) = 0) then RegDeleteKeyIncludingSubkeys(HKCU, Key)
    else InstallLog('UNINSTALL: preserved registration owned by another installation: ' + Key);
end;

procedure RemoveAddinRegistry();
var I: Integer; Host: String;
begin
  for I := 0 to 2 do
  begin
    if I = 0 then Host := 'Excel' else if I = 1 then Host := 'Word' else Host := 'PowerPoint';
    RemoveOwnedRegistration(Format(CanonicalRegAddinsFmt, [Host]), Host);
    RemoveOwnedRegistration(Format(LegacyRegAddinsFmt, ['16.0', Host]), Host);
    RemoveOwnedRegistration(Format(LegacyRegAddinsFmt, ['15.0', Host]), Host);
  end;
end;

function RegisterHost(const Host: String): Boolean;
var Key, Manifest, ReadBack: String; LoadReadBack: Cardinal;
begin
  Result := False;
  if not IsHostInstalled(Host) then exit;
  if not FileExists(ExpandConstant('{app}') + '\OMNIX.' + Host + '.vsto') then
  begin
    InstallLog('REGISTRATION_ERROR [' + Host + ']: deployment manifest is missing.');
    exit;
  end;

  RemoveHostRegistration(Host);
  Key := Format(CanonicalRegAddinsFmt, [Host]);
  Manifest := ManifestUri(Host);

  RegWriteStringValue(HKCU, Key, 'Description', 'OMNIX AI Office');
  RegWriteStringValue(HKCU, Key, 'FriendlyName', 'OMNIX');
  RegWriteDWordValue(HKCU, Key, 'LoadBehavior', 3);
  RegWriteStringValue(HKCU, Key, 'Manifest', Manifest);

  if not RegQueryStringValue(HKCU, Key, 'Manifest', ReadBack) then exit;
  if not RegQueryDWordValue(HKCU, Key, 'LoadBehavior', LoadReadBack) then exit;

  Result := (CompareText(ReadBack, Manifest) = 0) and (LoadReadBack = 3);
  InstallLog('Canonical VSTO registration [' + Host + '] path=HKCU\' + Key + ' manifest=' + ReadBack + ' load=' + IntToStr(LoadReadBack) + ' pass=' + B2S(Result));
end;

procedure RemoveMaintenanceTask();
var ResultCode: Integer; Helper: String;
begin
  Helper := ExpandConstant('{app}') + '\install-maintenance-task.ps1';
  if FileExists(Helper) then
  begin
    RunSetupPowerShell('-NoProfile -NonInteractive -File "' + Helper + '" -InstallDir "' + ExpandConstant('{app}') + '" -Remove', ResultCode);
    if ResultCode = 0 then exit;
  end;
  Exec(ExpandConstant('{sys}') + '\schtasks.exe', '/Delete /TN "' + MaintenanceTaskName + '" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function InstallMaintenanceTask(): Boolean;
var ResultCode: Integer; Helper: String;
begin
  Result := False;
  Helper := ExpandConstant('{app}') + '\install-maintenance-task.ps1';
  if not FileExists(Helper) then exit;
  RunSetupPowerShell('-NoProfile -NonInteractive -File "' + Helper + '" -InstallDir "' + ExpandConstant('{app}') + '"', ResultCode);
  Result := (ResultCode = 0);
  InstallLog('Maintenance task install exit=' + IntToStr(ResultCode));
end;

function RunRegistrationMaintenance(): Boolean;
var ResultCode: Integer; ScriptPath: String;
begin
  Result := False;
  ScriptPath := ExpandConstant('{app}') + '\office-registration-maintenance.ps1';
  if not FileExists(ScriptPath) then exit;
  RunSetupPowerShell('-NoProfile -NonInteractive -File "' + ScriptPath + '" -InstallDir "' + ExpandConstant('{app}') + '" -Quiet', ResultCode);
  Result := (ResultCode = 0);
  InstallLog('Immediate registration maintenance exit=' + IntToStr(ResultCode));
end;

function InitializeSetup(): Boolean;
var GateDecision: Integer; GateMessage: String;
begin
  Result := True;
  HostList := nil;
  OlderHostList := nil;
  InstallVerificationFailed := False;
  VstoRestartNeeded := False;
  MaintenanceTaskInstalled := False;

  ForceDirectories(ExpandConstant('{localappdata}') + '\OMNIX\logs');
  InstallStage('InitializeSetup');
  InstallLog('=== OMNIX setup initialized ({#MyAppVersion}{#VariantSuffix}) ===');

  DetectHosts();

  { Hard compatibility gate, before the wizard and before anything is
    touched: Windows 10/11 (build >= 10240) + Office 2013+. Applies to
    both Lite and Offline. Uninstall is never gated. }
  GateDecision := CompatGateDecision(WindowsBuildDetected, HighestOfficeMajor, OlderOfficeDetected);
  if GateDecision >= 2 then
  begin
    GateMessage := CompatGateMessage(GateDecision);
    Log(GateMessage);
    InstallLog('COMPAT_GATE_BLOCK decision=' + IntToStr(GateDecision) + ': ' + GateMessage);
    SuppressibleMsgBox(GateMessage, mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;
  if GateDecision = 1 then
  begin
    InstallLog('COMPAT_GATE_WARN older Office hosts=[' + OlderHostsSummary() +
      ']; registering only for Office 2013+ hosts=[' + HostsSummary() + ']');
    SuppressibleMsgBox(CustomMessage('CompatOlderOfficeWarning') + #13#10 +
      '(' + OlderHostsSummary() + ')', mbInformation, MB_OK, IDOK);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var VstoExe, AcquireError: String; ResultCode, Decision, GateDecision: Integer; RecoveryRequested: Cardinal;
begin
  Result := '';
  NeedsRestart := False;
  InstallStage('PrepareToInstall');
  try
    DetectHosts();
    { Re-check the hard gate here too (defense in depth): a refusal here
      still happens before any download or touching an existing install. }
    GateDecision := CompatGateDecision(WindowsBuildDetected, HighestOfficeMajor, OlderOfficeDetected);
    if GateDecision >= 2 then
    begin
      Result := CompatGateMessage(GateDecision);
      InstallLog('COMPAT_GATE_BLOCK (PrepareToInstall) decision=' + IntToStr(GateDecision));
      exit;
    end;
    if HostList.Count = 0 then
    begin
      Result := CompatGateMessage(4);
      exit;
    end;
    if IsProcessRunning('excel.exe') or IsProcessRunning('winword.exe') or IsProcessRunning('powerpnt.exe') then
    begin
      Result := 'Close Excel, Word and PowerPoint, then retry installation. Save your work first.';
      exit;
    end;
    if not IsDotNetInstalled(net48, 0) then
    begin
      Result := 'Microsoft .NET Framework 4.8 or later is required. Install it from Microsoft, then run OMNIX Setup again.';
      exit;
    end;
    if VstoRestartNeeded then
    begin
      NeedsRestart := True;
      Result := 'Restart Windows to finish installing Microsoft VSTO Runtime, then run OMNIX Setup again.';
      exit;
    end;
    if not VstoRuntimeInstalled() then
    begin
      { Complete prerequisites before touching an existing OMNIX installation.
        Offline extracts the bundled redistributable; Lite downloads it from
        Microsoft (consent + hash/signature verification). Any failure aborts
        here, preserving the existing installation. }
      if not AcquireVstoRedist(VstoExe, AcquireError) then
      begin
        Result := AcquireError;
        exit;
      end;
      if not ShellExec('runas', VstoExe, '/q /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
      begin
        Result := 'Microsoft VSTO Runtime installation could not start or was cancelled. The existing OMNIX installation was preserved.';
        exit;
      end;
      InstallLog('VSTO Runtime prerequisite exit=' + IntToStr(ResultCode));
      RecoveryRequested := 0;
      RegQueryDWordValue(HKCU, 'Software\OMNIX\Setup', 'RuntimeRecoveryRequested', RecoveryRequested);
      Decision := RuntimeDecision(ResultCode, VstoRuntimeInstalled(), RecoveryRequested <> 0);
      if (Decision = 1) or (Decision = 4) then
      begin
        RegWriteDWordValue(HKCU, 'Software\OMNIX\Setup', 'RuntimeRecoveryRequested', 1);
        VstoRestartNeeded := True;
        NeedsRestart := True;
        if Decision = 1 then
          Result := 'Restart Windows to finish installing Microsoft VSTO Runtime, then run OMNIX Setup again.'
        else
          Result := 'Microsoft reported success, but OMNIX cannot verify VSTO Runtime. Restart Windows once and retry. If verification still fails, repair Microsoft VSTO Runtime and inspect install-debug.log.';
        exit;
      end;
      if Decision = 2 then
      begin
        Result := 'VSTO Runtime remains unverified after a recovery restart was requested. If you already restarted, repair Microsoft VSTO Runtime and inspect install-debug.log. Repeated restarts are not a confirmed fix. The existing installation was preserved.';
        exit;
      end;
      if Decision <> 0 then
      begin
        Result := 'Microsoft VSTO Runtime installation failed (exit ' + IntToStr(ResultCode) + '). The existing OMNIX installation was preserved.';
        exit;
      end;
    end;
    InstallStage('PrepareToInstallComplete');
    InstallLog('PrepareToInstall hosts=[' + HostsSummary() + ']');
  except
    Result := 'OMNIX could not detect Microsoft Office: ' + GetExceptionMessage;
    InstallLog('OFFICE_DETECTION_ERROR: ' + GetExceptionMessage);
  end;
end;

function GetCustomSetupExitCode(): Integer;
begin
  if InstallVerificationFailed then Result := 10 else Result := 0;
end;

function UpdateReadyMemo(const Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
#ifdef OfflineBundle
  Result := 'Installer: Offline (Microsoft VSTO Runtime bundled; no download)' + NewLine +
#else
  Result := 'Installer: Lite (Microsoft VSTO Runtime, about 39.9 MB, is downloaded from Microsoft only if it is missing)' + NewLine +
#endif
            'Office hosts detected: ' + HostsSummary() + NewLine +
            'VSTO registration: HKCU\Software\Microsoft\Office\<Host>\Addins\OMNIX' + NewLine;
  if OlderOfficeDetected then
    Result := Result + CustomMessage('CompatOlderOfficeWarning') +
      ' (' + OlderHostsSummary() + ')' + NewLine;
  Result := Result +
            'Install folder: ' + ExpandConstant('{localappdata}') + '\Programs\OMNIX' + NewLine + NewLine +
            'OMNIX modifies only its own add-in registration. Office Trust Center and Resiliency remain unchanged.' + NewLine;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  I, ResultCode, TrustResultCode: Integer;
  AllOk, DeploymentOk: Boolean;
  CertPath, CertClassifier, DeploymentDetail: String;
  DeploymentDetailRaw: AnsiString;
begin
  if CurStep = ssInstall then
  begin
    InstallStage('ssInstall');
    InstallLog('=== OMNIX install begin ===');
    InstallVerificationFailed := True;
    RemoveMaintenanceTask();
    PreserveOfficeResiliencyState();
    { Inno Setup owns file replacement and rollback; never delete the install tree here. }
  end;

  if CurStep = ssPostInstall then
  begin
    InstallStage('ssPostInstall');
    AllOk := True;
    DeploymentOk := True;
    TrustResultCode := -1;

    CertPath := ExpandConstant('{app}') + '\install-vsto-trust.ps1';
    CertClassifier := '-NoProfile -File "' + CertPath + '" -InstallDir "' + ExpandConstant('{app}') + '" -HostNames "';
    for I := 0 to HostList.Count - 1 do
    begin
      if I > 0 then CertClassifier := CertClassifier + ',';
      CertClassifier := CertClassifier + HostList[I];
    end;
    CertClassifier := CertClassifier + '"';
    if WizardSilent then CertClassifier := CertClassifier + ' -Silent';
    ResultCode := -1;
    if not FileExists(CertPath) then
    begin
      InstallLog('DEPLOYMENT_ERROR: install-vsto-trust.ps1 is missing.');
      DeploymentOk := False;
    end
    else if not RunSetupPowerShell(CertClassifier, ResultCode) then DeploymentOk := False
    else if ResultCode <> 0 then DeploymentOk := False;
    TrustResultCode := ResultCode;
    { No addstore operation: Microsoft VSTOInstaller owns normal deployment trust.
      Its ClickOnce-cache deployment is NOT the registration mechanism:
      RegisterHost below writes the canonical HKCU Manifest=...|vstolocal
      entry (Microsoft's Windows-Installer deployment model), which loads
      the add-in from the install folder. A silent VSTOInstaller refusal
      (untrusted self-signed publisher, exit -1 in CI with the cert present
      in every store) must therefore not suppress registration; Office
      shows its trust prompt on first load instead. Deployment failure is
      a loud warning, registration/verification failure stays fatal. }
    if not DeploymentOk then
      InstallLog('DEPLOYMENT_WARNING: Microsoft VSTOInstaller deployment did not complete; continuing with canonical |vstolocal registration. Office may ask to trust OMNIX on first load.');

    InstallStage('VstoTrustHelperDone allOk=' + B2S(DeploymentOk) + ' exit=' + IntToStr(TrustResultCode));
    if not DeploymentOk then
    begin
      { Surface the helper's exact deployment diagnostic (VSTOInstaller exit
        code, publisher store state, VSTO event-log exception) as a stage
        marker so CI annotations show the root cause, not just exit=10. }
      DeploymentDetailRaw := '';
      if LoadStringFromFile(ExpandConstant('{localappdata}') + '\OMNIX\logs\vsto-deployment.log', DeploymentDetailRaw) then
      begin
        DeploymentDetail := Trim(DeploymentDetailRaw);
        StringChange(DeploymentDetail, #13#10, ' | ');
        StringChange(DeploymentDetail, #10, ' | ');
        StringChange(DeploymentDetail, '%', '%25');
        if Length(DeploymentDetail) > 900 then
          DeploymentDetail := Copy(DeploymentDetail, 1, 900);
        if DeploymentDetail <> '' then
          InstallStage('VstoDeploymentDetail ' + DeploymentDetail);
      end;
    end;
    for I := 0 to HostList.Count - 1 do
      if not RegisterHost(HostList[I]) then AllOk := False;
    InstallStage('RegistrationDone allOk=' + B2S(AllOk));

    if AllOk then
      if not RunRegistrationMaintenance() then AllOk := False;

    if AllOk then
    begin
      MaintenanceTaskInstalled := InstallMaintenanceTask();
      if not MaintenanceTaskInstalled then
        InstallLog('MAINTENANCE_WARNING: optional current-user re-scan task was not installed.');
    end
    else InstallLog('MAINTENANCE_SKIPPED: earlier deployment or registration failed.');
    InstallStage('MaintenanceDone allOk=' + B2S(AllOk) + ' taskInstalled=' + B2S(MaintenanceTaskInstalled));

    if AllOk and (not VstoRestartNeeded) then
    begin
      if FileExists(ExpandConstant('{app}') + '\post-install-verify.ps1') then
      begin
        if not RunSetupPowerShell('-NoProfile -File "' + ExpandConstant('{app}') + '\post-install-verify.ps1"', ResultCode) then
          AllOk := False;
        InstallLog('post-install-verify exit=' + IntToStr(ResultCode));
        if ResultCode <> 0 then AllOk := False;
      end
      else
      begin
        InstallLog('VERIFICATION_ERROR: post-install-verify.ps1 is missing.');
        AllOk := False;
      end;
    end;

    InstallStage('PostInstallHelpersDone allOk=' + B2S(AllOk));
    InstallVerificationFailed := not AllOk;
    InstallLog('=== OMNIX install end verified=' + B2S(AllOk) + ' restart=' + B2S(VstoRestartNeeded) + ' ===');

    if not AllOk then
      SuppressibleMsgBox('OMNIX files were installed, but Office add-in verification FAILED.' #13#10#13#10 +
             'Send this bug file complete for support: ' + ExpandConstant('{localappdata}') + '\OMNIX\logs\omnix-bugs.json', mbError, MB_OK, IDOK)
    else if VstoRestartNeeded then
      SuppressibleMsgBox('OMNIX was installed. Restart Windows before the first Office test because the Microsoft VSTO Runtime requested a restart.', mbInformation, MB_OK, IDOK)
    else if not DeploymentOk then
      SuppressibleMsgBox('OMNIX was installed and registered for: ' + HostsSummary() + #13#10#13#10 +
             'Open Excel, Word or PowerPoint. Office may ask whether to trust/install OMNIX the first time; choose Install. The OMNIX Ribbon tab should then load.', mbInformation, MB_OK, IDOK)
    else
      SuppressibleMsgBox('OMNIX was installed and registered for: ' + HostsSummary() + #13#10#13#10 +
             'Open Excel, Word or PowerPoint. The OMNIX Ribbon tab should load automatically.', mbInformation, MB_OK, IDOK);
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := not (IsProcessRunning('excel.exe') or IsProcessRunning('winword.exe') or IsProcessRunning('powerpnt.exe'));
  if not Result then SuppressibleMsgBox('Close Excel, Word and PowerPoint before uninstalling OMNIX.', mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  CertMarker, DevThumbprintText: String;
  DevThumbprintRaw: AnsiString;
begin
  if CurUninstallStep = usUninstall then
  begin
    RemoveMaintenanceTask();
    RemoveAddinRegistry();
    PreserveOfficeResiliencyState();

    CertMarker := ExpandConstant('{app}') + '\dev-cert-thumbprint.txt';
    DevThumbprintRaw := '';
    DevThumbprintText := '';
    if FileExists(CertMarker) and LoadStringFromFile(CertMarker, DevThumbprintRaw) then
    begin
      DevThumbprintText := Trim(DevThumbprintRaw);
      if DevThumbprintText <> '' then
      begin
        Exec(ExpandConstant('{cmd}'), '/C certutil -user -delstore ' + TrustedPubStore + ' "' + DevThumbprintText + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
        Exec(ExpandConstant('{cmd}'), '/C certutil -user -delstore ' + RootStore + ' "' + DevThumbprintText + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      end;
    end;

    InstallLog('=== OMNIX uninstall: canonical + legacy OMNIX registration removed; Office Resiliency preserved ===');
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    { SuppressibleMsgBox: silent uninstall must never hang on this prompt;
      default IDNO keeps settings/history (learning recipes survive reinstall). }
    if SuppressibleMsgBox('Also remove OMNIX settings and chat history (' + ExpandConstant('{localappdata}') + '\OMNIX)?' + #13#10 +
              'Choose Yes only if you do NOT plan to reinstall.', mbConfirmation, MB_YESNO, IDNO) = IDYES then
      DelTree(ExpandConstant('{localappdata}') + '\OMNIX', True, True, True);
  end;
end;
