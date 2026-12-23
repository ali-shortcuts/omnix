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
;     side-by-side only warns. Registration is version-agnostic, so the
;     add-in's runtime gate keeps OMNIX passive inside the older host.
;   * Detect actual Excel/Word/PowerPoint executables before registration.
;   * Register only OMNIX-owned keys.
;   * Never clear Office Resiliency/DisabledItems/CrashingAddinList.
;   * Never change Trust Center or bypass Office policy.
; ============================================================================

#define MyAppName "OMNIX"
#ifndef MyAppVersion
  #define MyAppVersion "0.2"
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
; /DVstoSha256=<hex> (computed from its signature-verified copy), and
; passes the version the same bare way (/DMyAppVersion=0.2-smoke).
; An ISCC /D<name>=<value> value is stored as a RAW string, not parsed
; as an ISPP expression (ISPP ParseDefinition: MakeStr(Value, V)), so
; it must NOT be quoted: /DMyAppVersion='0.2-smoke' makes the quote
; characters part of the value, and every {#...} emission then carries
; them literally -- in [Code] the appVersion line expanded to
; '... "v'0.2-smoke",' and Pascal Script aborted ("comma expected",
; PR209 windows-smoke lines 175, then 187 after a Copy()-based
; normalization that could not help because the quotes are content,
; not syntax). When the hash define is empty, the downloaded file is
; still Authenticode-checked for a valid Microsoft signer before it
; is launched.
#ifndef VstoSha256
  #define VstoSha256 ""
#endif
; Normalize both command-line values once, here, by stripping any
; quote characters a caller may have wrapped them in; the in-script
; double-quoted defaults above are already bare text. Every use site
; below emits only the *Text form, so [Setup] version/filename and
; [Code] Pascal strings stay quote-free either way.
#define MyAppVersionText StringChange(StringChange(MyAppVersion, "'", ""), '"', '')
#define VstoSha256Text StringChange(StringChange(VstoSha256, "'", ""), '"', '')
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
AppVersion={#MyAppVersionText}
AppVerName={#MyAppName} {#MyAppVersionText}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\OMNIX
DisableDirPage=yes
DefaultGroupName=OMNIX
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=OMNIX-Setup-{#MyAppVersionText}{#VariantSuffix}
SetupIconFile=..\build\omni.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
; Per-user only, deliberately NO PrivilegesRequiredOverridesAllowed: the
; dialog/command-line override would let Setup run in admin install mode
; (possibly as a different account), which would put {localappdata}, the
; HKCU VSTO registration, the maintenance task and the uninstall entry
; under that other account while Office runs as the real user — the tab
; would never appear for them. The only elevation in this installer is
; the separate Microsoft VSTO Runtime prerequisite (ShellExec 'runas').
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
english.CompatOlderOfficeWarning=An older Office (before 2013) was also detected. OMNIX works only in Office 2013 or newer and stays inactive in the older Office.%nیک نسخه قدیمی Office (پیش از 2013) هم یافت شد. OMNIX فقط در Office 2013 یا جدیدتر کار می‌کند و در Office قدیمی غیرفعال می‌ماند.
english.VstoDownloadPrompt=Microsoft VSTO Runtime is not installed.%n%nDownload it now from Microsoft (about 39.9 MB)?%nChoose No to cancel and use the Offline installer instead, which needs no download.%n%nMicrosoft VSTO Runtime نصب نیست. اکنون از Microsoft دانلود شود (حدود 39.9 MB)؟ برای لغو و استفاده از نصب‌کنندهٔ آفلاین، No را انتخاب کنید؛ آن دانلود نمی‌خواهد.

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
Name: "{group}\Rescan Office Integration"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy RemoteSigned -File ""{app}\office-registration-maintenance.ps1"" -InstallDir ""{app}"""; WorkingDir: "{app}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"

; Upgrade hygiene: Inno Setup never removes files a newer payload no
; longer ships, so a helper staged by an old build would linger in the
; install folder forever. classify-dev-cert.ps1 runs at packaging time
; only (package.ps1) and is deliberately not staged any more; delete the
; stale copy an older install left behind. A vstor_redist.exe inside
; the app folder is likewise never the copy Setup runs (that lives in
; the temp folder) and must not linger as a stale, runnable
; prerequisite. InstallDelete runs as the first installation step and
; is not rolled back on cancel, so only provably dead files may be
; listed here -- never anything the surviving previous installation
; still needs.
[InstallDelete]
Type: files; Name: "{app}\classify-dev-cert.ps1"
Type: files; Name: "{app}\vstor_redist.exe"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{localappdata}\OMNIX"
Type: filesandordirs; Name: "{userappdata}\OMNIX"
Type: filesandordirs; Name: "{userprograms}\OMNIX"
Type: filesandordirs; Name: "{userprofile}\OMNIX"
; Deliberately NO TEMP/TMP entries here: an undefined environment
; variable constant expands to an empty string (Inno Setup constants
; documentation), which would turn the entry into a root-relative
; recursive delete of \OMNIX on the current drive. The guarded
; usPostUninstall sweep deletes the TEMP/TMP OMNIX trees with an
; empty-value check and locked-file retries instead.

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
  InstallTrustPending: Boolean;
  VstoRestartNeeded: Boolean;
  MaintenanceTaskInstalled: Boolean;
  EvidenceFinalWritten: Boolean;
  InstallEventSeq: Integer;
  UninstallWarningCount: Integer;
  UninstallWarningText: String;
  OfficeReopenWarned: Boolean;
  ProbeImageName: String;
  ProbeFound: Boolean;
  ProbeSawError: Boolean;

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
  { failed=0 / "Error": field names are not failures (Ali file). }
  else if (Pos('FAILED=0', U) > 0) and (Pos('FAILED=', U) =
           Pos('FAILED=0', U)) then Result := 'info'
  else if ((Pos('ERROR', U) > 0) and (Pos('"ERROR":', U) = 0)) or
          (Pos('FAIL', U) > 0) or
          (Pos('BLOCK', U) > 0) then Result := 'error'
  else if (Pos('WARNING', U) > 0) or (Pos('WARN', U) > 0) or
          (Pos('SKIPPED', U) > 0) then Result := 'warning'
  else Result := 'info';
end;

function BugCategory(const Line: String): String;
begin
  if Pos('UNINSTALL', Uppercase(Line)) > 0 then Result := 'uninstall'
  else Result := 'install';
end;

function BugStatus(const Line: String): String;
var Sev: String;
begin
  Sev := BugSeverity(Line);
  if (Sev = 'error') or (Sev = 'fatal') then Result := 'failed'
  else if Sev = 'warning' then Result := 'warning'
  else Result := 'recorded';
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
        '  "appVersion": "v{#MyAppVersionText}",' + #13#10 +
        '  "createdLocal": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '",' + #13#10 +
        '  "updatedLocal": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '",' + #13#10 +
        '  "bugFile": "%LOCALAPPDATA%\\OMNIX\\logs\\omnix-bugs.json",' + #13#10 +
        '  "privacy": "Redacted. No API keys, prompts or document content intentionally stored.",' + #13#10 +
        '  "environment": {},' + #13#10 +
        '  "droppedEvents": 0,' + #13#10 +
        '  "summary": {"eventCount": 1},' + #13#10 +
        '  "events": [{' + #13#10 +
        '    "tsLocal": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '",' + #13#10 +
        '    "seq": 0, "sessionId": "installer", "traceId": "no-trace",' + #13#10 +
        '    "severity": "info", "category": "install",' + #13#10 +
        '    "operation": "installer_started", "status": "start",' + #13#10 +
        '    "summary": "install/installer_started start",' + #13#10 +
        '    "durationMs": 0, "host": "", "officeVersion": "",' + #13#10 +
        '    "message": "OMNIX installer started; full installer events are in install-events.jsonl and merged into the About bug report."' + #13#10 +
        '  }]' + #13#10 +
        '}' + #13#10, False);
  except
  end;
end;

procedure InstallBugEvent(const Line: String);
var LogDir, EventsFile, SafeLine: String; EventsSize: Int64;
begin
  try
    LogDir := ExpandConstant('{localappdata}') + '\OMNIX\logs';
    ForceDirectories(LogDir);
    EnsureBugMonitorFile(LogDir);
    { Privacy + bounds: helper command lines embed the per-user install
      path (username). The sendable events file stores the placeholder,
      never the profile path; and it rotates at 1 MB instead of growing
      for the life of the machine. Timestamps are local time and are
      labelled tsLocal — Setup has no UTC clock, so tsUtc was a lie. }
    SafeLine := Line;
    StringChange(SafeLine, ExpandConstant('{localappdata}'), '%LOCALAPPDATA%');
    EventsFile := LogDir + '\install-events.jsonl';
    { FileSize64, not FileSize: in Pascal Script FileSize takes a
      var Integer size, FileSize64 (since Inno Setup 6.1) takes the
      var Int64 declared above. Passing EventsSize to FileSize is a
      type mismatch and aborted ISCC 6.7.1 at this line (PR209
      windows-smoke, line 223 col 68). }
    if FileExists(EventsFile) and FileSize64(EventsFile, EventsSize) and
       (EventsSize > 1048576) then
    begin
      DeleteFile(EventsFile + '.1');
      RenameFile(EventsFile, EventsFile + '.1');
    end;
    InstallEventSeq := InstallEventSeq + 1;
    SaveStringToFile(EventsFile,
      '{"seq":' + IntToStr(InstallEventSeq) +
      ',"sessionId":"installer","traceId":"no-trace","tsLocal":"' +
      GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') +
      '","severity":"' + BugSeverity(Line) +
      '","category":"' + BugCategory(Line) +
      '","operation":"' + BugCategory(Line) + 'er' +
      '","status":"' + BugStatus(Line) +
      '","summary":"' + BugJsonEscape(Copy(SafeLine, 1, 240)) +
      '","durationMs":0,"host":"","officeVersion":"","message":"' +
      BugJsonEscape(SafeLine) + '"}' + #13#10, True);
  except
  end;
end;

procedure InstallLog(const Line: String);
var
  LogDir, Full: String;
  LogSize: Int64;
begin
  try
    LogDir := ExpandConstant('{localappdata}') + '\OMNIX\logs';
    ForceDirectories(LogDir);
    Full := LogDir + '\install-debug.log';
    { Bounded like install-events.jsonl: every Setup run appends helper
      output here, so without rotation the sendable evidence log grew
      for the life of the machine. One 1 MB generation is kept. }
    if FileExists(Full) and FileSize64(Full, LogSize) and
       (LogSize > 1048576) then
    begin
      DeleteFile(Full + '.1');
      RenameFile(Full, Full + '.1');
    end;
    SaveStringToFile(Full, GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '  ' + Line + #13#10, True);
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

{ Uninstall failures must not vanish into the log folder uninstall then
  deletes. Every uninstall warning is counted and accumulated here; the
  final verification in usPostUninstall reports them (dialog + a residue
  report on the Desktop) instead of a silent false-complete success. }
procedure UninstallWarn(const Line: String);
begin
  UninstallWarningCount := UninstallWarningCount + 1;
  UninstallWarningText := UninstallWarningText + '- ' + Line + #13#10;
  InstallLog(Line);
end;

{ Delete a registry key and read back: a delete that silently failed
  (ACL, locked hive) must surface as an uninstall warning, never as a
  false 'removed' log line. }
procedure DeleteRegKeyVerified(const Key: String);
begin
  if not RegKeyExists(HKCU, Key) then exit;
  RegDeleteKeyIncludingSubkeys(HKCU, Key);
  if RegKeyExists(HKCU, Key) then
    UninstallWarn('REGISTRY_WARNING: key could not be removed: HKCU\' + Key);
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

{ --- Pre-managed evidence -------------------------------------------------
  One structured snapshot Setup writes even when managed OMNIX code never
  loads (tab missing, VSTO trust pending, registration wrong): outcome,
  detected Windows/Office, helper exit codes and the per-host canonical
  registration read-back (LoadBehavior + manifest kind/file name only —
  never the user-profile path). Written at ssInstall (in_progress, so a
  hard Setup crash still leaves evidence), at ssPostInstall (final
  outcome), on elevation/compat blocks and on uninstall. The add-in
  imports it into omnix-bugs.json; OMNIX-Diagnose.bat prints it. }
function EvidenceBool(B: Boolean): String;
begin
  if B then Result := 'true' else Result := 'false';
end;

function RegistrationEvidence(const Host: String): String;
var
  Key, Manifest, Kind, ManifestBase, LoadJson: String;
  LoadBehavior: Cardinal;
  HasLoad: Boolean;
  I, BaseStart: Integer;
begin
  Key := Format(CanonicalRegAddinsFmt, [Host]);
  Manifest := '';
  LoadBehavior := 0;
  HasLoad := RegQueryDWordValue(HKCU, Key, 'LoadBehavior', LoadBehavior);
  if not RegQueryStringValue(HKCU, Key, 'Manifest', Manifest) then Manifest := '';
  if Manifest = '' then Kind := 'missing'
  else if Pos('|vstolocal', Lowercase(Manifest)) > 0 then Kind := 'vstolocal'
  else Kind := 'other';
  { Evidence must not invent state when the add-in never loads: a
    missing/wrong-type LoadBehavior is null (not 0, which is a real
    Microsoft value meaning do-not-load), and manifestFile is the
    actual basename found (never the profile path), not the expected
    name asserted regardless of what registration really points at. }
  if HasLoad then LoadJson := IntToStr(LoadBehavior) else LoadJson := 'null';
  ManifestBase := Trim(Manifest);
  if Pos('|', ManifestBase) > 0 then
    ManifestBase := Copy(ManifestBase, 1, Pos('|', ManifestBase) - 1);
  BaseStart := 1;
  for I := 1 to Length(ManifestBase) do
    if (ManifestBase[I] = '\') or (ManifestBase[I] = '/') then
      BaseStart := I + 1;
  ManifestBase := Copy(ManifestBase, BaseStart, Length(ManifestBase));
  Result := '"' + Host + '":{"registered":' +
    EvidenceBool(HasLoad or (Manifest <> '')) +
    ',"loadBehavior":' + LoadJson +
    ',"manifestKind":"' + Kind + '"' +
    ',"manifestFile":"' + BugJsonEscape(ManifestBase) + '"' +
    ',"manifestMatchesHost":' +
    EvidenceBool(Pos('OMNIX.' + Uppercase(Host) + '.VSTO', Uppercase(Manifest)) > 0) + '}';
end;

procedure WritePreManagedEvidence(const Outcome: String;
  const DeploymentOk, RegistrationOk, MaintenanceOk: Boolean;
  const TrustExit, VerifyExit: Integer);
var LogDir, HostsJson, Json: String; I: Integer;
begin
  try
    LogDir := ExpandConstant('{localappdata}') + '\OMNIX\logs';
    ForceDirectories(LogDir);
    HostsJson := '';
    if HostList <> nil then
      for I := 0 to HostList.Count - 1 do
      begin
        if I > 0 then HostsJson := HostsJson + ',';
        HostsJson := HostsJson + '"' + BugJsonEscape(HostList[I]) + '"';
      end;
    Json :=
      '{' + #13#10 +
      '  "schema": 1,' + #13#10 +
      '  "kind": "omnix-pre-managed-evidence",' + #13#10 +
      '  "app": "OMNIX",' + #13#10 +
      '  "appVersion": "v{#MyAppVersionText}",' + #13#10 +
      '  "variant": "' + Copy('{#VariantSuffix}', 2, 20) + '",' + #13#10 +
      '  "generatedLocal": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '",' + #13#10 +
      '  "outcome": "' + BugJsonEscape(Outcome) + '",' + #13#10 +
      '  "windowsBuild": ' + IntToStr(WindowsBuildDetected) + ',' + #13#10 +
      '  "highestOfficeMajor": ' + IntToStr(HighestOfficeMajor) + ',' + #13#10 +
      '  "olderOfficeDetected": ' + EvidenceBool(OlderOfficeDetected) + ',' + #13#10 +
      '  "hosts": [' + HostsJson + '],' + #13#10 +
      '  "deploymentOk": ' + EvidenceBool(DeploymentOk) + ',' + #13#10 +
      '  "registrationOk": ' + EvidenceBool(RegistrationOk) + ',' + #13#10 +
      '  "maintenanceOk": ' + EvidenceBool(MaintenanceOk) + ',' + #13#10 +
      '  "maintenanceTaskInstalled": ' + EvidenceBool(MaintenanceTaskInstalled) + ',' + #13#10 +
      '  "trustPending": ' + EvidenceBool(InstallTrustPending) + ',' + #13#10 +
      '  "restartNeeded": ' + EvidenceBool(VstoRestartNeeded) + ',' + #13#10 +
      '  "trustExitCode": ' + IntToStr(TrustExit) + ',' + #13#10 +
      '  "verifyExitCode": ' + IntToStr(VerifyExit) + ',' + #13#10 +
      '  "registration": {' +
        RegistrationEvidence('Excel') + ',' +
        RegistrationEvidence('Word') + ',' +
        RegistrationEvidence('PowerPoint') + '},' + #13#10 +
      '  "noteEn": "Written by Setup before/without managed OMNIX code loading. Send omnix-bugs.json complete; it imports this evidence.",' + #13#10 +
      { noteFa is JSON \u-escaped on purpose: SaveStringToFile takes an
        AnsiString, so a literal Persian string would be mangled to '?'
        on any Windows whose ANSI codepage is not Persian. The escaped
        form is pure ASCII in the file and every JSON reader decodes it
        back to the Persian sentence. }
      '  "noteFa": "\u0627\u06cc\u0646 \u0633\u0646\u062f \u0631\u0627 \u0646\u0635\u0628\u200c\u06a9\u0646\u0646\u062f\u0647 \u067e\u06cc\u0634 \u0627\u0632 \u0628\u0627\u0631\u06af\u0630\u0627\u0631\u06cc \u06a9\u062f OMNIX \u0646\u0648\u0634\u062a\u0647 \u0627\u0633\u062a\u061b \u0641\u0627\u06cc\u0644 omnix-bugs.json \u0631\u0627 \u06a9\u0627\u0645\u0644 \u0628\u0641\u0631\u0633\u062a\u06cc\u062f."' + #13#10 +
      '}' + #13#10;
    SaveStringToFile(LogDir + '\pre-managed-evidence.json', Json, False);
  except
  end;
end;

procedure ProcessProbeOutput(const S: String; const Error, FirstLine: Boolean);
begin
  if Error then ProbeSawError := True;
  if Pos(Uppercase(ProbeImageName), Uppercase(S)) > 0 then ProbeFound := True;
end;

function IsProcessRunning(const ImageName: String): Boolean;
var ResultCode: Integer;
begin
  ResultCode := -1;
  ProbeImageName := ImageName;
  ProbeFound := False;
  ProbeSawError := False;
  { Fail closed: if the probe itself cannot run, assume the host may be
    running rather than uninstalling/installing under a live Office.
    The old tasklist-piped-to-find shape failed OPEN: a tasklist error
    (access denied, WMI/service failure) made find exit 1, exactly like
    "not running", so Setup proceeded under a possibly live Office.
    Reading the probe output directly separates the three outcomes:
    image line found = running; clean exit with no match = not running;
    error output or a nonzero exit without a match = unknown = running. }
  if not ExecAndLogOutput(ExpandConstant('{cmd}'),
       '/C tasklist /FI "IMAGENAME eq ' + ImageName + '" /NH',
       '', SW_HIDE, ewWaitUntilTerminated, ResultCode, @ProcessProbeOutput) then
  begin
    Result := True;
    exit;
  end;
  Result := ProbeFound or ProbeSawError or (ResultCode <> 0);
end;

{ --- Compatibility gate: Windows 10/11 + Office 2013+ (hard), older
      Office side-by-side only warns. Decision logic lives in
      runtime-policy.iss (CompatGateDecision) and is mirrored in C#
      (CompatibilityGate). A host counts as supported only with positive
      version evidence >= 15; an App Paths entry pointing at Office14
      (or an unknown custom folder) never registers. --- }

// A relative registry path would resolve against Setup's current
// directory: nondeterministic host evidence, and the maintenance scan
// (logon, unrelated current directory) could never reproduce it. Only
// a rooted drive or UNC path counts as Office evidence.
function IsRootedWinPath(const P: String): Boolean;
begin
  Result := ((Length(P) >= 3) and (Copy(P, 2, 1) = ':') and
             ((Copy(P, 3, 1) = '\') or (Copy(P, 3, 1) = '/'))) or
            (Copy(P, 1, 2) = '\\') or (Copy(P, 1, 2) = '//');
end;

{ Registry path evidence may be REG_EXPAND_SZ (%ProgramFiles%\...).
  RegQueryStringValue returns it unexpanded, so without this the
  installer missed a custom-folder Office that the maintenance script
  (which expands) detects -- the two detectors must agree. Undefined
  variables stay literal and then fail the rooted-path check. }
function ExpandEnvVars(const S: String): String;
var
  I, Start: Integer;
  Name, Value: String;
begin
  Result := '';
  I := 1;
  while I <= Length(S) do
  begin
    if S[I] = '%' then
    begin
      Start := I;
      I := I + 1;
      while (I <= Length(S)) and (S[I] <> '%') do I := I + 1;
      if I <= Length(S) then
      begin
        Name := Copy(S, Start + 1, I - Start - 1);
        Value := GetEnv(Name);
        if Value <> '' then Result := Result + Value
        else Result := Result + Copy(S, Start, I - Start + 1);
        I := I + 1;
      end
      else
        Result := Result + Copy(S, Start, Length(S) - Start + 1);
    end
    else
    begin
      Result := Result + S[I];
      I := I + 1;
    end;
  end;
end;

function RegistryAppPath(const Exe: String): String;
var P: String;
begin
  Result := '';
  if IsWin64 then
    if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\' + Exe, '', P) then
    begin
      P := ExpandEnvVars(RemoveQuotes(P));
      if IsRootedWinPath(P) and FileExists(P) then begin Result := P; exit; end;
    end;
  if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\' + Exe, '', P) then
  begin
    P := ExpandEnvVars(RemoveQuotes(P));
    if IsRootedWinPath(P) and FileExists(P) then begin Result := P; exit; end;
  end;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\App Paths\' + Exe, '', P) then
  begin
    P := ExpandEnvVars(RemoveQuotes(P));
    if IsRootedWinPath(P) and FileExists(P) then Result := P;
  end;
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
  Exe, AppPath, P, Ver, Leaf: String;
  I, J, Major: Integer;
begin
  SupportedMajor := 0;
  OlderMajor := 0;
  Exe := HostExeName(Host);
  if Exe = '' then exit;

  AppPath := RegistryAppPath(Exe);
  if AppPath <> '' then
    NoteOfficeEvidence(OfficeMajorFromPath(AppPath), SupportedMajor, OlderMajor);

  CheckOfficeFolder(ExpandConstant('{commonpf32}'), 'root\Office16', Exe, 16, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{commonpf32}'), 'Office16', Exe, 16, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{commonpf32}'), 'root\Office15', Exe, 15, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{commonpf32}'), 'Office15', Exe, 15, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{commonpf32}'), 'Office14', Exe, 14, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{commonpf32}'), 'Office12', Exe, 12, SupportedMajor, OlderMajor);
  if IsWin64 then
  begin
    CheckOfficeFolder(ExpandConstant('{commonpf64}'), 'root\Office16', Exe, 16, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{commonpf64}'), 'Office16', Exe, 16, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{commonpf64}'), 'root\Office15', Exe, 15, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{commonpf64}'), 'Office15', Exe, 15, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{commonpf64}'), 'Office14', Exe, 14, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{commonpf64}'), 'Office12', Exe, 12, SupportedMajor, OlderMajor);
  end;

  { MSI installs in custom folders: versioned InstallRoot + host exe.
    Common AND per-host InstallRoot, HKLM (both views) AND HKCU --
    exactly the maintenance scan's evidence set. Reading only HKLM
    Common here made Setup refuse "no Office" for a per-user MSI
    install the logon scan would happily have registered. }
  for I := 0 to 3 do
  begin
    if I = 0 then begin Ver := '16.0'; Major := 16; end
    else if I = 1 then begin Ver := '15.0'; Major := 15; end
    else if I = 2 then begin Ver := '14.0'; Major := 14; end
    else begin Ver := '12.0'; Major := 12; end;
    for J := 0 to 1 do
    begin
      if J = 0 then Leaf := 'Common' else Leaf := Host;
      if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Office\' + Ver + '\' + Leaf + '\InstallRoot', 'Path', P) then
      begin
        P := ExpandEnvVars(RemoveQuotes(P));
        if IsRootedWinPath(P) and FileExists(AddBackslash(P) + Exe) then
          NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
      end;
      if IsWin64 then
        if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Office\' + Ver + '\' + Leaf + '\InstallRoot', 'Path', P) then
        begin
          P := ExpandEnvVars(RemoveQuotes(P));
          if IsRootedWinPath(P) and FileExists(AddBackslash(P) + Exe) then
            NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
        end;
      if RegQueryStringValue(HKCU, 'Software\Microsoft\Office\' + Ver + '\' + Leaf + '\InstallRoot', 'Path', P) then
      begin
        P := ExpandEnvVars(RemoveQuotes(P));
        if IsRootedWinPath(P) and FileExists(AddBackslash(P) + Exe) then
          NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
      end;
    end;
  end;

  { Click-to-Run: only to version a host exe whose folder gave no
    evidence. VersionToReport and the older ClientVersionToReport name,
    both registry views -- again matching the maintenance scan. }
  if (AppPath <> '') and (SupportedMajor = 0) and (OlderMajor = 0) then
  begin
    if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration', 'VersionToReport', P) then
      NoteOfficeEvidence(OfficeMajorFromVersion(P), SupportedMajor, OlderMajor);
    if (SupportedMajor = 0) and (OlderMajor = 0) then
      if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration', 'ClientVersionToReport', P) then
        NoteOfficeEvidence(OfficeMajorFromVersion(P), SupportedMajor, OlderMajor);
    if (SupportedMajor = 0) and (OlderMajor = 0) and IsWin64 then
      if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration', 'VersionToReport', P) then
        NoteOfficeEvidence(OfficeMajorFromVersion(P), SupportedMajor, OlderMajor);
    if (SupportedMajor = 0) and (OlderMajor = 0) and IsWin64 then
      if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration', 'ClientVersionToReport', P) then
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

{ Authenticode check via PowerShell: valid signature, Microsoft signer
  (anchored O= component, so a lookalike subject such as
  O=Microsoft Corporation Ltd cannot pass). Runs for BOTH the downloaded
  (Lite) and bundled (Offline) redistributable before either is executed
  elevated: a tampered Offline payload must not get a UAC prompt for an
  unverified binary. }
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
    '''(^|,\s*)O=Microsoft Corporation(,|$)'') { exit 0 } else { exit 1 }"';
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
  if not VerifyMicrosoftSignature(VstoExe) then
  begin
    ErrorMessage := 'The bundled Microsoft VSTO Runtime failed signature verification and was not run. ' +
      'Download a complete OMNIX installer from the official release. ' +
      'The existing OMNIX installation was preserved.';
    exit;
  end;
  Result := True;
#else
  if not WizardSilent then
    if MsgBox(CustomMessage('VstoDownloadPrompt'),
         mbConfirmation, MB_YESNO) <> IDYES then
    begin
      ErrorMessage := 'Microsoft VSTO Runtime is required but the download was declined. ' +
        'Run OMNIX-Setup-{#MyAppVersionText}-Offline.exe instead (no download needed), ' +
        'or install the runtime from Microsoft, then retry. The existing OMNIX installation was preserved.';
      exit;
    end;
  InstallLog('VSTO Runtime download starting (SHA-256 pinned=' +
    B2S('{#VstoSha256Text}' <> '') + '): {#VstoDownloadUrl}');
  try
    { Raises on network failure or SHA-256 mismatch (when a hash is pinned). }
    DownloadedBytes := DownloadTemporaryFile('{#VstoDownloadUrl}', 'vstor_redist.exe',
      '{#VstoSha256Text}', @OnVstoDownloadProgress);
  except
    InstallLog('VSTO_DOWNLOAD_ERROR: ' + GetExceptionMessage);
    ErrorMessage := 'Microsoft VSTO Runtime could not be downloaded from Microsoft. ' +
      'Check the Internet connection and retry, or run OMNIX-Setup-{#MyAppVersionText}-Offline.exe ' +
      'instead (no download needed). The existing OMNIX installation was preserved.';
    exit;
  end;
  InstallLog('VSTO Runtime downloaded: ' + IntToStr(DownloadedBytes) + ' bytes.');
  { Size sanity mirroring the CI fetch gate: the real redistributable is
    ~41.6 MB, so anything under 10 MB is a truncated/error response, never
    a runnable prerequisite. Hash pin + Authenticode below remain the
    authority; this only fails faster with the same safe abort. }
  if (DownloadedBytes < 10000000) or (not FileExists(VstoExe)) then
  begin
    ErrorMessage := 'Microsoft VSTO Runtime download did not produce a usable file. ' +
      'Run OMNIX-Setup-{#MyAppVersionText}-Offline.exe instead (no download needed). ' +
      'The existing OMNIX installation was preserved.';
    exit;
  end;
  if not VerifyMicrosoftSignature(VstoExe) then
  begin
    ErrorMessage := 'The downloaded Microsoft VSTO Runtime failed signature verification and was not run. ' +
      'Run OMNIX-Setup-{#MyAppVersionText}-Offline.exe instead (no download needed). ' +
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

{ Dual-deployment duplicates: Microsoft VSTOInstaller /Install creates its
  own Addins subkey (typically OMNIX.<Host>) next to the canonical OMNIX
  key this installer registers with |vstolocal. Left in place, real Office
  loads the add-in twice (duplicate tab/pane, double startup). Remove only
  OMNIX-named subkeys that are provably ours: the Manifest references this
  host's OMNIX.<Host>.vsto, or FriendlyName/Description match the exact
  pair the host projects ship. A foreign OMNIX-prefixed add-in is kept. }
function IsOwnedDuplicateAddinKey(const Host, RootKey, SubKeyName: String): Boolean;
var
  Key, Manifest, FriendlyName, Description: String;
begin
  Result := False;
  if Pos('OMNIX', Uppercase(SubKeyName)) <> 1 then exit;
  { The canonical OMNIX key and the legacy versioned OMNIX keys are
    owned by their own exact-manifest paths (RemoveOwnedRegistration /
    RemoveHostRegistration), never by the duplicate sweep. A
    WOW6432Node OMNIX key has no other owner path, so only there is
    the plain OMNIX name collected as a duplicate. }
  if (CompareText(SubKeyName, 'OMNIX') = 0) and
     (Pos('WOW6432NODE', Uppercase(RootKey)) = 0) then exit;
  Key := RootKey + '\' + SubKeyName;
  Manifest := '';
  FriendlyName := '';
  Description := '';
  RegQueryStringValue(HKCU, Key, 'Manifest', Manifest);
  RegQueryStringValue(HKCU, Key, 'FriendlyName', FriendlyName);
  RegQueryStringValue(HKCU, Key, 'Description', Description);
  Result := (Pos('OMNIX.' + Uppercase(Host) + '.VSTO', Uppercase(Manifest)) > 0) or
    ((CompareText(FriendlyName, 'OMNIX') = 0) and
     (CompareText(Description, 'OMNIX AI Office') = 0)) or
    { Empty plain OMNIX key in the WOW6432Node root: no manifest, no
      friendly pair, no other owner path -- partial residue only. }
    ((CompareText(SubKeyName, 'OMNIX') = 0) and
     (Pos('WOW6432NODE', Uppercase(RootKey)) > 0) and
     (Manifest = '') and (FriendlyName = '') and (Description = ''));
end;

procedure RemoveDuplicateAddinKeysInRoot(const Host, RootKey: String);
var
  Names: TArrayOfString;
  I: Integer;
  Key: String;
begin
  if not RegGetSubkeyNames(HKCU, RootKey, Names) then exit;
  for I := 0 to GetArrayLength(Names) - 1 do
    if IsOwnedDuplicateAddinKey(Host, RootKey, Names[I]) then
    begin
      Key := RootKey + '\' + Names[I];
      DeleteRegKeyVerified(Key);
      if not RegKeyExists(HKCU, Key) then
        InstallLog('Removed duplicate OMNIX add-in key: HKCU\' + Key);
    end;
end;

{ Every per-user Addins root an OMNIX-shaped key can hide in, mirroring
  Get-AddinsRootPaths in office-registration-maintenance.ps1: canonical
  versionless, legacy 16.0/15.0, and the WOW6432Node residue root.
  Walking only the canonical root left legacy/WOW duplicates behind on
  install, stale cleanup and uninstall alike. HKLM (all-users, both
  registry views) is never written or deleted by this per-user
  installer; the maintenance audit reports such keys for an
  administrator. There is no ProgID/CLSID COM registration: OMNIX is a
  manifest-based VSTO add-in. }
procedure RemoveDuplicateAddinKeys(const Host: String);
begin
  RemoveDuplicateAddinKeysInRoot(Host, 'Software\Microsoft\Office\' + Host + '\Addins');
  RemoveDuplicateAddinKeysInRoot(Host, 'Software\Microsoft\Office\16.0\' + Host + '\Addins');
  RemoveDuplicateAddinKeysInRoot(Host, 'Software\Microsoft\Office\15.0\' + Host + '\Addins');
  RemoveDuplicateAddinKeysInRoot(Host, 'Software\WOW6432Node\Microsoft\Office\' + Host + '\Addins');
end;

procedure RemoveHostRegistration(const Host: String);
var Key: String;
begin
  Key := Format(CanonicalRegAddinsFmt, [Host]);
  if RegKeyExists(HKCU, Key) then
  begin
    DeleteRegKeyVerified(Key);
    if not RegKeyExists(HKCU, Key) then
      InstallLog('Removed canonical OMNIX key: HKCU\' + Key);
  end;

  Key := Format(LegacyRegAddinsFmt, ['16.0', Host]);
  DeleteRegKeyVerified(Key);
  Key := Format(LegacyRegAddinsFmt, ['15.0', Host]);
  DeleteRegKeyVerified(Key);
  RemoveDuplicateAddinKeys(Host);
end;

{ Canonical manifest URI. Percent-encode the characters that would
  otherwise corrupt the URI or disagree with the maintenance script's
  System.Uri form: a profile folder with a space (common) must produce
  %20 here, or office-registration-maintenance.ps1 sees a mismatch,
  rewrites the value, and uninstall then fails to recognise its own
  registration. '%' is encoded first so existing escapes are not
  double-processed. Non-ASCII folders stay literal here; the
  maintenance script compares unescaped equivalence for those. }
// The install folder with any trailing backslash stripped (a root or
// UNC-share install would otherwise produce a doubled separator), plus
// this host's deployment manifest file name.
function ManifestFilePath(const Host: String): String;
var App: String;
begin
  App := ExpandConstant('{app}');
  while (Length(App) > 0) and (Copy(App, Length(App), 1) = '\') do
    App := Copy(App, 1, Length(App) - 1);
  Result := App + '\OMNIX.' + Host + '.vsto';
end;

// System.Uri form of a forward-slashed absolute path: a drive path
// takes file:///C:/..., a UNC path takes file://server/share/... .
// Prefixing a UNC path with file:/// yields file://///server/...,
// which the maintenance scan would rewrite to the System.Uri form and
// uninstall would then fail to recognise as its own registration.
function ManifestUriPrefix(const P: String): String;
begin
  if Copy(P, 1, 2) = '//' then Result := 'file:'
  else Result := 'file:///';
end;

function ManifestUri(const Host: String): String;
var P: String;
begin
  P := ManifestFilePath(Host);
  StringChange(P, '\', '/');
  StringChange(P, '%', '%25');
  StringChange(P, ' ', '%20');
  StringChange(P, '#', '%23');
  Result := ManifestUriPrefix(P) + P + '|vstolocal';
end;

{ The maintenance script writes the System.Uri form of the manifest URI,
  which percent-encodes non-ASCII profile folders (UTF-8) and reserved
  characters that ManifestUri leaves literal. Reproduce that form here so
  uninstall still recognises its own registration after a maintenance
  repair rewrote it, instead of preserving it as another installation's. }
procedure AppendPercentByte(var Encoded: String; const B: Integer);
begin
    { IntToHex is Delphi SysUtils, NOT registered in Inno Pascal Script
    (ISCC 6.7.1 abort, line 840). Format %.2x is the registered form:
    zero-padded two-digit uppercase hex, matching System.Uri. }
  Encoded := Encoded + '%' + Format('%.2x', [B]);
end;

procedure AppendPercentUtf8(var Encoded: String; const Cp: Integer);
begin
  if Cp < $80 then AppendPercentByte(Encoded, Cp)
  else if Cp < $800 then
  begin
    AppendPercentByte(Encoded, $C0 or (Cp shr 6));
    AppendPercentByte(Encoded, $80 or (Cp and $3F));
  end
  else if Cp < $10000 then
  begin
    AppendPercentByte(Encoded, $E0 or (Cp shr 12));
    AppendPercentByte(Encoded, $80 or ((Cp shr 6) and $3F));
    AppendPercentByte(Encoded, $80 or (Cp and $3F));
  end
  else
  begin
    AppendPercentByte(Encoded, $F0 or (Cp shr 18));
    AppendPercentByte(Encoded, $80 or ((Cp shr 12) and $3F));
    AppendPercentByte(Encoded, $80 or ((Cp shr 6) and $3F));
    AppendPercentByte(Encoded, $80 or (Cp and $3F));
  end;
end;

function ManifestUriEncoded(const Host: String): String;
var
  P, Encoded: String;
  I, Code, NextCode, HighSurrogate: Integer;
begin
  P := ManifestFilePath(Host);
  StringChange(P, '\', '/');
  Encoded := '';
  I := 1;
  while I <= Length(P) do
  begin
    Code := Ord(P[I]);
    { Read the look-ahead before the test so the surrogate check never
      indexes past the end of the string, whatever the boolean
      evaluation order of the Pascal Script engine. }
    if I < Length(P) then NextCode := Ord(P[I + 1]) else NextCode := 0;
    if (Code >= $D800) and (Code <= $DBFF) and
       (NextCode >= $DC00) and (NextCode <= $DFFF) then
    begin
      HighSurrogate := Code;
      Code := $10000 + ((HighSurrogate - $D800) shl 10) + (NextCode - $DC00);
      AppendPercentUtf8(Encoded, Code);
      I := I + 2;
    end
    else if (Code > 127) or (Pos(P[I], ' %#[]^`') > 0) or
            (Code = 123) or (Code = 125) then
    begin
      AppendPercentUtf8(Encoded, Code);
      I := I + 1;
    end
    else
    begin
      Encoded := Encoded + P[I];
      I := I + 1;
    end;
  end;
  Result := ManifestUriPrefix(Encoded) + Encoded + '|vstolocal';
end;

{ True only when the key exists with no values and no subkeys. }
function IsEmptyRegKey(const Key: String): Boolean;
var
  Names: TArrayOfString;
begin
  Result := False;
  if not RegKeyExists(HKCU, Key) then exit;
  { Fail closed: a failed enumeration proves nothing about the key,
    so it must never be treated as empty and deleted. }
  if not RegGetValueNames(HKCU, Key, Names) then exit;
  if GetArrayLength(Names) > 0 then exit;
  if not RegGetSubkeyNames(HKCU, Key, Names) then exit;
  if GetArrayLength(Names) > 0 then exit;
  Result := True;
end;

procedure RemoveOwnedRegistration(const Key, Host: String);
var
  Actual, Expected, LegacyExpected, EncodedExpected: String;
  PlainExpected, ShortExpected, FriendlyName, Description: String;
begin
  Expected := ManifestUri(Host);
  EncodedExpected := ManifestUriEncoded(Host);
  { Pre-encoding installers (and only they) wrote the raw path, so a
    profile folder containing a space produced a literal-space URI.
    Accept that legacy form too, or uninstall would strand the key. }
  LegacyExpected := ManifestFilePath(Host);
  StringChange(LegacyExpected, '\', '/');
  { Other shapes of THIS installation's manifest that older/manual
    registration wrote: plain path, file:// (two slashes), and any of
    these without the |vstolocal suffix. All still name exactly this
    install folder's manifest file, so they are provably ours even
    when the FriendlyName/Description pair below is missing or altered;
    another installation's manifest (different folder) still compares
    unequal and is preserved. Surrounding whitespace is trimmed for
    the same reason: a padded own value must not survive uninstall and
    make Office chase a deleted manifest. }
  PlainExpected := ManifestFilePath(Host);
  ShortExpected := 'file://' + LegacyExpected + '|vstolocal';
  LegacyExpected := ManifestUriPrefix(LegacyExpected) + LegacyExpected + '|vstolocal';
  Actual := '';
  FriendlyName := '';
  Description := '';
  RegQueryStringValue(HKCU, Key, 'Manifest', Actual);
  Actual := Trim(Actual);
  RegQueryStringValue(HKCU, Key, 'FriendlyName', FriendlyName);
  RegQueryStringValue(HKCU, Key, 'Description', Description);
  if (CompareText(Actual, Expected) = 0) or
     (CompareText(Actual, EncodedExpected) = 0) or
     (CompareText(Actual, LegacyExpected) = 0) or
     (CompareText(Actual, ShortExpected) = 0) or
     (CompareText(Actual, PlainExpected) = 0) or
     (CompareText(Actual, PlainExpected + '|vstolocal') = 0) or
     (CompareText(Actual, Copy(Expected, 1, Length(Expected) - 10)) = 0) or
     (CompareText(Actual, Copy(EncodedExpected, 1, Length(EncodedExpected) - 10)) = 0) or
     (CompareText(Actual, Copy(LegacyExpected, 1, Length(LegacyExpected) - 10)) = 0) or
     (CompareText(Actual, Copy(ShortExpected, 1, Length(ShortExpected) - 10)) = 0) or
     { Align with maintenance/duplicate-sweep ownership: exact pair plus a
       manifest referencing this host's OMNIX deployment (ClickOnce cache,
       moved install) is ours, not another installation's. }
     ((CompareText(FriendlyName, 'OMNIX') = 0) and
      (CompareText(Description, 'OMNIX AI Office') = 0) and
      (Pos('OMNIX.' + Uppercase(Host) + '.VSTO', Uppercase(Actual)) > 0)) then
    DeleteRegKeyVerified(Key)
  else if Actual = '' then
  begin
    { Partial own key: the exact FriendlyName/Description pair the host
      projects ship, but the Manifest value was lost or never written.
      It cannot load anything and no other installation can be using
      it, yet the old exact-manifest-only check preserved it through
      every stale cleanup and uninstall. A pair key WITH another
      installation's manifest is still preserved below. }
    if (CompareText(FriendlyName, 'OMNIX') = 0) and
       (CompareText(Description, 'OMNIX AI Office') = 0) then
      DeleteRegKeyVerified(Key)
    else if (Trim(FriendlyName) = '') and (Trim(Description) = '') and
       IsEmptyRegKey(Key) then
      { Completely empty OMNIX-named key (no values, no subkeys): it
        cannot load anything and no other installation can be using
        it, yet it was preserved with a warning through every
        uninstall. A key carrying any other value stays preserved. }
      DeleteRegKeyVerified(Key)
    else if RegKeyExists(HKCU, Key) then
      UninstallWarn('UNINSTALL_WARNING: preserved registration owned by another installation: ' + Key);
  end
  else UninstallWarn('UNINSTALL_WARNING: preserved registration owned by another installation: ' + Key);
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
    RemoveDuplicateAddinKeys(Host);
  end;
end;

function HostWasDetected(const Host: String): Boolean;
var I: Integer;
begin
  Result := False;
  if HostList = nil then exit;
  for I := 0 to HostList.Count - 1 do
    if CompareText(HostList[I], Host) = 0 then begin Result := True; exit; end;
end;

{ A host that was registered by an earlier install but is no longer a
  supported installed Office (uninstalled, or replaced by a pre-2013
  version) must not keep a live OMNIX registration: a later older Office
  would try to load an add-in that no longer supports it. Only keys owned
  by this installation (manifest points into the install folder) or
  provable duplicates
  are removed; another installation's registration is preserved. }
procedure RemoveStaleHostRegistrations();
var I: Integer; Host: String;
begin
  for I := 0 to 2 do
  begin
    if I = 0 then Host := 'Excel' else if I = 1 then Host := 'Word' else Host := 'PowerPoint';
    if not HostWasDetected(Host) then
    begin
      RemoveOwnedRegistration(Format(CanonicalRegAddinsFmt, [Host]), Host);
      RemoveOwnedRegistration(Format(LegacyRegAddinsFmt, ['16.0', Host]), Host);
      RemoveOwnedRegistration(Format(LegacyRegAddinsFmt, ['15.0', Host]), Host);
      RemoveDuplicateAddinKeys(Host);
    end;
  end;
end;

function RegisterHost(const Host: String): Boolean;
var Key, Manifest, ReadBack, FriendlyReadBack, DescriptionReadBack: String; LoadReadBack: Cardinal;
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
  { Write the fully percent-encoded (System.Uri) form, not the partial
    ManifestUri form: a profile folder with non-ASCII characters (e.g. a
    Persian Windows username) or brackets/braces left literal is a
    malformed file URI for VSTO, and the maintenance script's unescaped
    comparison would call it correct and never repair it. ManifestUri
    remains only as a legacy form uninstall/stale-cleanup recognises. }
  Manifest := ManifestUriEncoded(Host);

  { LoadBehavior=3 LAST: Microsoft documents that a load error flips
    LoadBehavior 3 -> 2, where it stays. Writing 3 before Manifest
    existed let an Office start in between (user, logon task, COM
    verify) attempt the load, fail on the missing manifest, and leave
    the finished registration disabled until the next repair. }
  RegWriteStringValue(HKCU, Key, 'Manifest', Manifest);
  RegWriteStringValue(HKCU, Key, 'Description', 'OMNIX AI Office');
  RegWriteStringValue(HKCU, Key, 'FriendlyName', 'OMNIX');
  RegWriteDWordValue(HKCU, Key, 'LoadBehavior', 3);

  if not RegQueryStringValue(HKCU, Key, 'Manifest', ReadBack) then exit;
  if not RegQueryDWordValue(HKCU, Key, 'LoadBehavior', LoadReadBack) then exit;

  FriendlyReadBack := '';
  DescriptionReadBack := '';
  RegQueryStringValue(HKCU, Key, 'FriendlyName', FriendlyReadBack);
  RegQueryStringValue(HKCU, Key, 'Description', DescriptionReadBack);
  Result := (CompareText(ReadBack, Manifest) = 0) and (LoadReadBack = 3) and
    (CompareText(FriendlyReadBack, 'OMNIX') = 0) and
    (CompareText(DescriptionReadBack, 'OMNIX AI Office') = 0);
  InstallLog('Canonical VSTO registration [' + Host + '] path=HKCU\' + Key + ' manifest=' + ReadBack + ' load=' + IntToStr(LoadReadBack) + ' pass=' + B2S(Result));
end;

procedure RemoveMaintenanceTask();
var ResultCode: Integer; Helper: String;
begin
  Helper := ExpandConstant('{app}') + '\install-maintenance-task.ps1';
  if FileExists(Helper) then
  begin
    { The helper removes the task only when its action points at this
      installation's scanner. If it reports failure (or deliberately kept
      a task owned by another OMNIX installation), never force-delete by
      name here: that would break the other installation's maintenance. }
    RunSetupPowerShell('-NoProfile -NonInteractive -File "' + Helper + '" -InstallDir "' + ExpandConstant('{app}') + '" -Remove', ResultCode);
    if ResultCode <> 0 then
      UninstallWarn('MAINTENANCE_WARNING: maintenance task removal helper exit=' + IntToStr(ResultCode) + '; task left as-is.');
    exit;
  end;
  { Helper itself is gone (broken/partial install): the task action would
    point at a missing script, so removing it by name is the cleanup.
    Query first and read back after: schtasks /Delete exits nonzero when
    the task never existed, and warning then would brand a clean partial
    uninstall as residue (Desktop report) for a task that is not there. }
  InstallLog('MAINTENANCE_WARNING: install-maintenance-task.ps1 missing; removing maintenance task by name.');
  ResultCode := -1;
  if not Exec(ExpandConstant('{sys}') + '\schtasks.exe', '/Query /TN "' + MaintenanceTaskName + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    { schtasks itself could not run: presence is unknown, not absent.
      Fail closed with a residue warning instead of claiming clean. }
    UninstallWarn('MAINTENANCE_WARNING: schtasks could not run; maintenance task presence unknown.');
    exit;
  end;
  if ResultCode <> 0 then
  begin
    InstallLog('Maintenance task not present; nothing to remove by name.');
    exit;
  end;
  ResultCode := -1;
  Exec(ExpandConstant('{sys}') + '\schtasks.exe', '/Delete /TN "' + MaintenanceTaskName + '" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  InstallLog('schtasks delete exit=' + IntToStr(ResultCode));
  ResultCode := -1;
  if Exec(ExpandConstant('{sys}') + '\schtasks.exe', '/Query /TN "' + MaintenanceTaskName + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and
     (ResultCode = 0) then
    UninstallWarn('MAINTENANCE_WARNING: maintenance task still present after schtasks delete; maintenance task may remain.');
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
  { -RequireInstalledHost: Setup already detected supported hosts, so a
    maintenance scan that suddenly finds none is a detection divergence
    and must fail here instead of passing vacuously with zero hosts. }
  RunSetupPowerShell('-NoProfile -NonInteractive -File "' + ScriptPath + '" -InstallDir "' + ExpandConstant('{app}') + '" -RequireInstalledHost -Quiet', ResultCode);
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
  InstallTrustPending := False;
  VstoRestartNeeded := False;
  MaintenanceTaskInstalled := False;
  EvidenceFinalWritten := False;

  ForceDirectories(ExpandConstant('{localappdata}') + '\OMNIX\logs');
  InstallStage('InitializeSetup');
  InstallLog('=== OMNIX setup initialized ({#MyAppVersionText}{#VariantSuffix}) ===');
  InstallLog('Install mode: adminInstallMode=' + B2S(IsAdminInstallMode) +
    ' (per-user install required; admin mode would register OMNIX under the wrong account)');
  if IsAdminInstallMode then
  begin
    InstallLog('ELEVATION_BLOCK: Setup is running in admin install mode; OMNIX is per-user only.');
    EvidenceFinalWritten := True;
    WritePreManagedEvidence('blocked_elevation', False, False, False, -1, -1);
    SuppressibleMsgBox('OMNIX installs per user and must not be run as administrator for all users.' + #13#10 +
      'Close Setup and run it normally (without "Run as administrator") while signed in as the user who uses Office.',
      mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;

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
    EvidenceFinalWritten := True;
    WritePreManagedEvidence('blocked_compat_gate', False, False, False, -1, -1);
    SuppressibleMsgBox(GateMessage, mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;
  if GateDecision = 1 then
  begin
    { Registration itself is version-agnostic (one canonical HKCU key
      per host, read by every Office version); the add-in's runtime gate
      keeps OMNIX passive inside the pre-2013 host. }
    InstallLog('COMPAT_GATE_WARN older Office hosts=[' + OlderHostsSummary() +
      ']; supported hosts=[' + HostsSummary() +
      ']; runtime gate keeps OMNIX passive in the older Office');
    SuppressibleMsgBox(CustomMessage('CompatOlderOfficeWarning') + #13#10 +
      '(' + OlderHostsSummary() + ')', mbInformation, MB_OK, IDOK);
  end;
  { Latest-attempt evidence: launching Setup and cancelling at the
    wizard must not leave a previous version's installed_verified
    evidence standing as if it described this attempt. ssInstall and
    ssPostInstall overwrite this with in-progress/final outcomes, and
    DeinitializeSetup marks a cancel before ssInstall as incomplete. }
  WritePreManagedEvidence('setup_started', False, False, False, -1, -1);
end;

procedure DeinitializeSetup();
begin
  if (not EvidenceFinalWritten) and (HostList <> nil) then
    WritePreManagedEvidence('setup_incomplete_or_cancelled',
      False, False, False, -1, -1);
end;

{ Uninstall recursively deletes the install folder, so Setup must never
  accept a /DIR pointing at an existing non-OMNIX folder (Documents, a
  profile, a drive root): uninstall would delete the user's own files.
  A fresh/empty folder, or an existing OMNIX install (marker DLL or
  uninstaller present), is safe. }
function IsSafeAppDir(): Boolean;
var
  App: String;
  FindRec: TFindRec;
begin
  Result := False;
  App := ExpandConstant('{app}');
  while (Length(App) > 0) and (Copy(App, Length(App), 1) = '\') do
    App := Copy(App, 1, Length(App) - 1);
  if Length(App) <= 3 then exit;
  if not DirExists(App) then
  begin
    Result := True;
    exit;
  end;
  if FileExists(App + '\OMNIX.Excel.dll') or FileExists(App + '\unins000.exe') then
  begin
    Result := True;
    exit;
  end;
  if FindFirst(App + '\*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then exit;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
  Result := True;
end;

{ One-click update starts Setup while Office is open by definition.
  Aborting dead-ended the update (downloaded installer forgotten).
  Wait with Retry/Cancel so closing Office then Retry continues the
  same install; Cancel still aborts cleanly before touching files. }
function WaitForOfficeClose: Boolean;
begin
  Result := True;
  while IsProcessRunning('excel.exe') or IsProcessRunning('winword.exe') or
        IsProcessRunning('powerpnt.exe') do
  begin
    if SuppressibleMsgBox(
         'Close Excel, Word and PowerPoint to finish updating OMNIX, then choose Retry. Save your work first.' + #13#10#13#10 +
         'Choose Cancel to stop; the downloaded installer stays in your Temp folder and Check for updates can start again.',
         mbInformation, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      exit;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var VstoExe, AcquireError: String; ResultCode, Decision, GateDecision: Integer; RecoveryRequested: Cardinal;
begin
  Result := '';
  NeedsRestart := False;
  InstallStage('PrepareToInstall');
  try
    if not IsSafeAppDir() then
    begin
      Result := 'OMNIX cannot install into a folder that already contains other files. Choose an empty folder or the existing OMNIX folder.';
      InstallLog('APP_DIR_BLOCK: unsafe install folder refused: ' + ExpandConstant('{app}'));
      exit;
    end;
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
    if not WaitForOfficeClose() then
    begin
      Result := 'Installation cancelled while Office was open. Close Excel, Word and PowerPoint, then run OMNIX Setup again (or Check for updates inside OMNIX).';
      exit;
    end;
    { Stop a running maintenance-scan instance (logon race) without
      removing the task registration: the scan holds the maintenance
      script Setup is about to replace and rewrites add-in registration,
      so racing it can lock payload files or resurrect stale keys
      mid-upgrade. Best effort only -- no task / not running is fine,
      and the task itself is repaired in place at ssPostInstall. }
    ResultCode := -1;
    Exec(ExpandConstant('{sys}') + '\schtasks.exe', '/End /TN "' + MaintenanceTaskName + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    InstallLog('Maintenance task running instance stop exit=' + IntToStr(ResultCode) + ' (best effort; task registration preserved)');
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
    { Office may have been opened while the VSTO prerequisite was
      downloading/installing (the running check above predates it);
      copying over DLLs a live Office has loaded fails or half-upgrades.
      This is the last point Setup can still abort cleanly. }
    if not WaitForOfficeClose() then
    begin
      Result := 'Installation cancelled while Office was open. Close Excel, Word and PowerPoint, then run OMNIX Setup again (or Check for updates inside OMNIX).';
      exit;
    end;
    InstallStage('PrepareToInstallComplete');
    InstallLog('PrepareToInstall hosts=[' + HostsSummary() + ']');
  except
    Result := 'OMNIX could not detect Microsoft Office: ' + GetExceptionMessage;
    InstallLog('OFFICE_DETECTION_ERROR: ' + GetExceptionMessage);
  end;
end;

{ Setup exit codes beyond Inno Setup's own:
    0  installed and verified (add-in connected in Office), or a restart
       was requested by the VSTO Runtime prerequisite;
    10 installed but verification FAILED (registration, maintenance,
       payload identity, or the add-in did not connect even though
       Microsoft deployment/trust completed);
    11 installed and registered, but VSTO trust is still pending: the
       Microsoft deployment step did not complete (typically the
       publisher is not trusted yet) and the add-in therefore did not
       connect during verification. This is NOT a failed install: open
       Office once and choose Install when asked to trust OMNIX. }
function GetCustomSetupExitCode(): Integer;
begin
  if InstallVerificationFailed then Result := 10
  else if InstallTrustPending then Result := 11
  else Result := 0;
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
  I, ResultCode, TrustResultCode, VerifyResultCode: Integer;
  AllOk, DeploymentOk, RegistrationOk, MaintenanceOk: Boolean;
  CertPath, CertClassifier, DeploymentDetail: String;
  DeploymentDetailRaw: AnsiString;
begin
  if CurStep = ssInstall then
  begin
    InstallStage('ssInstall');
    InstallLog('=== OMNIX install begin ===');
    WritePreManagedEvidence('install_in_progress', False, False, False, -1, -1);
    InstallVerificationFailed := True;
    InstallTrustPending := False;
    { Do NOT remove the maintenance task here: ssInstall is before file
      replacement, so cancelling Setup after this point rolls the files
      back but could never roll the task removal back -- the surviving
      previous installation would silently lose its logon repair scan.
      The task is repaired in place at ssPostInstall (Register -Force
      with ownership checks in the helper), and removed only by the
      uninstaller. }
    PreserveOfficeResiliencyState();
    { Inno Setup owns file replacement and rollback; never delete the install tree here. }
  end;

  if CurStep = ssPostInstall then
  begin
    InstallStage('ssPostInstall');
    AllOk := True;
    DeploymentOk := True;
    RegistrationOk := True;
    MaintenanceOk := False;
    VerifyResultCode := -1;
    InstallTrustPending := False;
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
    { RegisterHost also removes the duplicate Addins key VSTOInstaller
      just created, so exactly one OMNIX registration per host remains. }
    for I := 0 to HostList.Count - 1 do
      if not RegisterHost(HostList[I]) then RegistrationOk := False;
    RemoveStaleHostRegistrations();
    InstallStage('RegistrationDone registrationOk=' + B2S(RegistrationOk));

    if RegistrationOk then
      MaintenanceOk := RunRegistrationMaintenance();

    { The maintenance task is installed unconditionally (its helper
      checks the scanner script exists and ownership): the logon
      re-scan is exactly what repairs registration later, so gating it
      on registration or the immediate scan already succeeding left
      precisely the broken installs -- the ones needing repair -- with
      no repair mechanism installed or refreshed. AllOk below still
      requires the task, so a task failure on an otherwise good
      install stays a loud verification failure. }
    MaintenanceTaskInstalled := InstallMaintenanceTask();
    if not MaintenanceTaskInstalled then
      InstallLog('MAINTENANCE_ERROR: current-user re-scan task was not installed; ' +
        'registration would not be repaired at logon, so this install is not verified.');
    InstallStage('MaintenanceDone maintenanceOk=' + B2S(MaintenanceOk) + ' taskInstalled=' + B2S(MaintenanceTaskInstalled));

    { AllOk must include the task: previously a failed/missing task
      helper still produced verified success (exit 0, "installed and
      registered") while logon repair silently did not exist. }
    AllOk := RegistrationOk and MaintenanceOk and MaintenanceTaskInstalled;
    if AllOk and (not VstoRestartNeeded) then
    begin
      if FileExists(ExpandConstant('{app}') + '\post-install-verify.ps1') then
      begin
        if not RunSetupPowerShell('-NoProfile -File "' + ExpandConstant('{app}') + '\post-install-verify.ps1"', ResultCode) then
          ResultCode := -1;
        VerifyResultCode := ResultCode;
        InstallLog('post-install-verify exit=' + IntToStr(VerifyResultCode));
        if VerifyResultCode <> 0 then
        begin
          { Exit 21 means: payload identity and registration shape are
            correct, but a registered host did not connect in Office.
            When Microsoft deployment/trust also did not complete, the
            expected cause is a pending first-load trust prompt, not a
            broken install — report trust-pending (exit 11), never
            FAILED. Any other verify code (20 no registration, 22
            payload identity, 24 registration shape, launch failure)
            stays a hard verification failure. }
          if (VerifyResultCode = 21) and (not DeploymentOk) then
          begin
            InstallTrustPending := True;
            InstallLog('TRUST_PENDING: OMNIX is installed and registered; Office trust is still pending. Open Office once and choose Install when asked to trust OMNIX.');
          end
          else
            AllOk := False;
        end;
      end
      else
      begin
        InstallLog('VERIFICATION_ERROR: post-install-verify.ps1 is missing.');
        AllOk := False;
      end;
    end;

    InstallStage('PostInstallHelpersDone allOk=' + B2S(AllOk) + ' trustPending=' + B2S(InstallTrustPending));
    InstallVerificationFailed := not AllOk;
    if AllOk and InstallTrustPending then
      WritePreManagedEvidence('installed_trust_pending', DeploymentOk, RegistrationOk, MaintenanceOk, TrustResultCode, VerifyResultCode)
    else if AllOk then
      WritePreManagedEvidence('installed_verified', DeploymentOk, RegistrationOk, MaintenanceOk, TrustResultCode, VerifyResultCode)
    else
      WritePreManagedEvidence('verification_failed', DeploymentOk, RegistrationOk, MaintenanceOk, TrustResultCode, VerifyResultCode);
    EvidenceFinalWritten := True;
    InstallLog('=== OMNIX install end verified=' + B2S(AllOk) + ' trustPending=' + B2S(InstallTrustPending) +
      ' deploymentOk=' + B2S(DeploymentOk) + ' restart=' + B2S(VstoRestartNeeded) + ' ===');

    if not AllOk then
      SuppressibleMsgBox('OMNIX files were installed, but Office add-in verification FAILED.' #13#10#13#10 +
             'Send this bug file complete for support: ' + ExpandConstant('{localappdata}') + '\OMNIX\logs\omnix-bugs.json', mbError, MB_OK, IDOK)
    else if InstallTrustPending then
      SuppressibleMsgBox('OMNIX was installed and registered for: ' + HostsSummary() + #13#10#13#10 +
             'One step remains: open Excel, Word or PowerPoint and choose Install when Office asks whether to trust OMNIX. The OMNIX Ribbon tab then loads automatically. This is not a failed install.', mbInformation, MB_OK, IDOK)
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

{ A certificate thumbprint is the 40-char SHA-1 hex value used by
  FindByThumbprint and by the physical-store registry key name.
  The marker file is data, not code: anything else must never reach the
  certutil command line. }
function IsHexThumbprint(const S: String): Boolean;
var I: Integer;
begin
  Result := (Length(S) = 40);
  if not Result then exit;
  for I := 1 to Length(S) do
    if Pos(Uppercase(Copy(S, I, 1)), '0123456789ABCDEF') = 0 then
    begin
      Result := False;
      exit;
    end;
end;

{ Development-certificate cleanup. package.ps1 stages
  dev-cert-thumbprint.txt only when the bundled OMNIX.cer is a self-signed
  development certificate (classify-dev-cert.ps1); a CA/production
  publisher certificate never gets a marker and is never removed.
  PR209 windows-smoke proved the old shape broken: fire-and-forget
  certutil through a cmd shell, exit code logged but the store never read
  back, and the certificate survived in CurrentUser TrustedPublisher.
  The staged remove-dev-cert.ps1 helper now removes the exact thumbprint
  via the X509Store API from the physical CurrentUser .Default
  TrustedPublisher + Root stores only (logical CurrentUser stores inherit
  LocalMachine copies, which a per-user uninstaller must never try to
  remove; never My, never a foreign certificate), verifies physical
  absence by reopening each .Default store, and exits nonzero if the owned
  certificate remains. It runs in usUninstall AFTER the Microsoft
  VSTOInstaller deployment removal, isolated in try/except, so it can
  never block the rest of uninstall -- including silent uninstall, which
  takes this exact same path with no prompt anywhere. Order is load
  bearing (PR209 bec20c4): the smoke harness seeds only CurrentUser
  TrustedPublisher, yet the certificate was present in CurrentUser Root
  after uninstall, proving the ClickOnce/VSTO trust machinery writes the
  current-user stores during deployment handling. Removing the
  certificate before VSTOInstaller /Uninstall re-validates the signed
  manifests therefore lets that machinery re-add it after the verified
  removal; cert cleanup must be the last trust-store writer. If the helper
  file itself is missing (partial install), fall back to certutil.exe by
  absolute system path with -Silent: no cmd shell, no PATH lookup, no
  quoting layer around the validated hex thumbprint. }
procedure RemoveDevCertificate();
var
  ResultCode: Integer;
  CertHelper, CertMarker, DevThumbprintText: String;
  DevThumbprintRaw: AnsiString;
begin
  try
    CertHelper := ExpandConstant('{app}') + '\remove-dev-cert.ps1';
    if FileExists(CertHelper) then
    begin
      RunSetupPowerShell('-NoProfile -NonInteractive -File "' + CertHelper +
        '" -InstallDir "' + ExpandConstant('{app}') + '"', ResultCode);
      if ResultCode = 0 then
        exit;
      { Helper ran and failed: NEVER fall through to certutil deletion.
        Exit 10 also means identity mismatch / invalid marker, where the
        helper deliberately touched no store; deleting by the marker
        thumbprint here would defeat that identity check and let a
        tampered marker in the user-writable install folder delete an
        arbitrary CurrentUser TrustedPublisher/Root certificate. The
        helper already tries certutil per store internally before
        reporting still-present, so nothing is lost by stopping here.
        The direct certutil path below is only for a MISSING helper
        (partial install), where no identity check could run at all. }
      if ResultCode = 10 then
        UninstallWarn('UNINSTALL_WARNING: development certificate identity check failed (exit 10); no certificate store was touched.')
      else
        UninstallWarn('UNINSTALL_WARNING: development certificate removal helper exit=' + IntToStr(ResultCode) +
          '; see DEV_CERT_REMOVAL lines above. No fallback deletion: a failed identity check must not be bypassed.');
      { A remaining development certificate is residue too: never a
        silent success (silent uninstall suppresses the box). }
      SuppressibleMsgBox('OMNIX was uninstalled, but its development certificate could not be removed ' +
        'from the Windows certificate store. See the OMNIX uninstall log for details.',
        mbError, MB_OK, IDOK);
      exit;
    end
    else
      UninstallWarn('UNINSTALL_WARNING: remove-dev-cert.ps1 missing; falling back to direct certutil removal.');
    CertMarker := ExpandConstant('{app}') + '\dev-cert-thumbprint.txt';
    DevThumbprintRaw := '';
    DevThumbprintText := '';
    if FileExists(CertMarker) and LoadStringFromFile(CertMarker, DevThumbprintRaw) then
    begin
      DevThumbprintText := Trim(DevThumbprintRaw);
      StringChange(DevThumbprintText, ' ', '');
      if IsHexThumbprint(DevThumbprintText) then
      begin
        Exec(ExpandConstant('{sys}') + '\certutil.exe',
          '-f -user -Silent -delstore ' + TrustedPubStore + ' ' + DevThumbprintText,
          '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
        InstallLog('Dev certificate removal CurrentUser\' + TrustedPubStore + ' exit=' + IntToStr(ResultCode));
        Exec(ExpandConstant('{sys}') + '\certutil.exe',
          '-f -user -Silent -delstore ' + RootStore + ' ' + DevThumbprintText,
          '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
        InstallLog('Dev certificate removal CurrentUser\' + RootStore + ' exit=' + IntToStr(ResultCode));
      end
      else
        UninstallWarn('UNINSTALL_WARNING: dev-cert-thumbprint.txt did not contain a valid hex thumbprint; no certificate store was touched.');
    end;
  except
    UninstallWarn('UNINSTALL_WARNING: development certificate cleanup error: ' + GetExceptionMessage);
  end;
end;

function RemoveTreeWithRetry(Path: String): Boolean;
var
  Attempt: Integer;
begin
  { Fail closed on anything that is not a fully rooted path below a
    drive/UNC root: an empty or root-relative value (undefined TEMP,
    TMP='\') must never become a recursive delete of '\OMNIX' or a
    drive root. Callers surface False as residue. }
  Path := Trim(Path);
  if (Length(Path) < 4) or
     ((Pos(':\', Path) <> 2) and (Copy(Path, 1, 2) <> '\\')) then
  begin
    Result := False;
    exit;
  end;
  Result := True;
  for Attempt := 1 to 5 do
  begin
    if not DirExists(Path) then exit;
    DelTree(Path, True, True, True);
    if not DirExists(Path) then exit;
    Sleep(400);
  end;
  Result := not DirExists(Path);
  { No InstallLog here: logging would recreate LocalAppData OMNIX logs
    after the sweep. The caller surfaces any residue to the user
    instead of silently reporting a complete uninstall. }
end;

{ Final read-back verification. Anything still present -- or any warning
  accumulated during uninstall -- is reported to the user and written to
  a residue report on the Desktop, OUTSIDE every swept folder, instead of
  vanishing with the deleted logs. No InstallLog here: it would recreate
  the LocalAppData OMNIX tree just swept. }
procedure VerifyUninstallComplete();
var
  Residue, ReportPath, TempDir, TmpDir, RootKey: String;
  Hosts: array[0..2] of String;
  Names: TArrayOfString;
  I, J, K: Integer;
begin
  Residue := '';
  if DirExists(ExpandConstant('{app}')) then
    Residue := Residue + '- install folder remains: ' + ExpandConstant('{app}') + #13#10;
  if DirExists(ExpandConstant('{localappdata}') + '\OMNIX') then
    Residue := Residue + '- LocalAppData OMNIX remains (settings/logs/history may remain)' + #13#10;
  if DirExists(ExpandConstant('{userappdata}') + '\OMNIX') then
    Residue := Residue + '- Roaming OMNIX remains (learning/skills may remain)' + #13#10;
  if DirExists(ExpandConstant('{userprograms}') + '\OMNIX') then
    Residue := Residue + '- Start Menu OMNIX group remains' + #13#10;
  { Path.GetTempPath falls back to the user profile when TMP/TEMP are
    unset, so captures can live in the profile OMNIX tree. }
  if DirExists(ExpandConstant('{userprofile}') + '\OMNIX') then
    Residue := Residue + '- user-profile OMNIX folder remains (captures/cache may remain)' + #13#10;
  { TEMP/TMP capture trees, with the same empty-value guard as the
    sweep: an undefined variable must not become a root-relative check. }
  TempDir := ExpandConstant('{%TEMP}');
  if (TempDir <> '') and DirExists(TempDir + '\OMNIX') then
    Residue := Residue + '- TEMP OMNIX folder remains (screenshots/cache may remain)' + #13#10;
  TmpDir := ExpandConstant('{%TMP}');
  if (TmpDir <> '') and (CompareText(TmpDir, TempDir) <> 0) and
     DirExists(TmpDir + '\OMNIX') then
    Residue := Residue + '- TMP OMNIX folder remains (screenshots/cache may remain)' + #13#10;
  if RegKeyExists(HKCU, 'Software\OMNIX') then
    Residue := Residue + '- registry key remains: HKCU\Software\OMNIX' + #13#10;
  Hosts[0] := 'Excel'; Hosts[1] := 'Word'; Hosts[2] := 'PowerPoint';
  for I := 0 to 2 do
  begin
    if RegKeyExists(HKCU, Format(CanonicalRegAddinsFmt, [Hosts[I]])) then
      Residue := Residue + '- ' + Hosts[I] + ' OMNIX add-in registration remains' + #13#10;
    if RegKeyExists(HKCU, Format(LegacyRegAddinsFmt, ['16.0', Hosts[I]])) or
       RegKeyExists(HKCU, Format(LegacyRegAddinsFmt, ['15.0', Hosts[I]])) then
      Residue := Residue + '- ' + Hosts[I] + ' legacy OMNIX registration remains' + #13#10;
    { Owned duplicate keys under every per-user Addins root (canonical,
      legacy, WOW6432Node): checking only canonical/legacy OMNIX let a
      surviving OMNIX.<Host> duplicate pass as a complete uninstall.
      Foreign OMNIX-prefixed keys are not ours and are not residue. }
    for K := 0 to 3 do
    begin
      if K = 0 then RootKey := 'Software\Microsoft\Office\' + Hosts[I] + '\Addins'
      else if K = 1 then RootKey := 'Software\Microsoft\Office\16.0\' + Hosts[I] + '\Addins'
      else if K = 2 then RootKey := 'Software\Microsoft\Office\15.0\' + Hosts[I] + '\Addins'
      else RootKey := 'Software\WOW6432Node\Microsoft\Office\' + Hosts[I] + '\Addins';
      if RegGetSubkeyNames(HKCU, RootKey, Names) then
        for J := 0 to GetArrayLength(Names) - 1 do
          if IsOwnedDuplicateAddinKey(Hosts[I], RootKey, Names[J]) then
            Residue := Residue + '- ' + Hosts[I] + ' duplicate OMNIX add-in registration remains: HKCU\' + RootKey + '\' + Names[J] + #13#10;
    end;
  end;
  ReportPath := ExpandConstant('{userdesktop}') + '\OMNIX-uninstall-residue.txt';
  if (Residue = '') and (UninstallWarningCount = 0) then
  begin
    { A clean uninstall must not leave an earlier failed uninstall's
      residue report on the Desktop claiming incompleteness. }
    DeleteFile(ReportPath);
    exit;
  end;
  if SaveStringToFile(ReportPath,
    'OMNIX uninstall did not remove everything.' + #13#10 +
    'Close Excel, Word and PowerPoint, restart Windows if asked, then delete the items below or reinstall and uninstall again.' + #13#10 + #13#10 +
    Residue + UninstallWarningText, False) then
    SuppressibleMsgBox('OMNIX uninstall finished, but some items could not be removed.' + #13#10 +
      'Details were saved to: ' + ReportPath, mbError, MB_OK, IDOK)
  else
    SuppressibleMsgBox('OMNIX uninstall finished, but some items could not be removed ' +
      'and the residue report could not be written to the Desktop:' + #13#10#13#10 +
      Residue + UninstallWarningText, mbError, MB_OK, IDOK);
end;

{ InitializeUninstall checks Office-running once, but the VSTO step can
  take minutes: Office reopened meanwhile loads OMNIX (registration is
  still present) and its shutdown flush recreates settings/logs after
  the sweep. Recheck at each uninstall step and surface it in the
  residue report instead of silently leaving data behind. }
procedure WarnIfOfficeReopened();
begin
  if OfficeReopenWarned then exit;
  if IsProcessRunning('excel.exe') or IsProcessRunning('winword.exe') or
     IsProcessRunning('powerpnt.exe') then
  begin
    OfficeReopenWarned := True;
    UninstallWarn('UNINSTALL_WARNING: Excel, Word or PowerPoint was opened during uninstall; OMNIX data may have been recreated after the sweep. Close Office and delete any remaining OMNIX folders.');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  TrustHelper, TmpDir, TempDir: String;
  Residue: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    WarnIfOfficeReopened();
    RemoveMaintenanceTask();
    { Dual-deployment residue: install ran Microsoft VSTOInstaller, which
      left a ClickOnce cache deployment and a VSTO inclusion-list trust
      entry. Remove that deployment through the same Microsoft tool
      (all three hosts: a deployment can exist for a host that has since
      been uninstalled) BEFORE the files and registry keys go away. A
      failure here is logged and never blocks uninstall; the registry
      cleanup below still removes every OMNIX Addins key. }
    TrustHelper := ExpandConstant('{app}') + '\install-vsto-trust.ps1';
    if FileExists(TrustHelper) then
    begin
      RunSetupPowerShell('-NoProfile -NonInteractive -File "' + TrustHelper +
        '" -InstallDir "' + ExpandConstant('{app}') +
        '" -HostNames "Excel,Word,PowerPoint" -Uninstall -Silent', ResultCode);
      if ResultCode <> 0 then
        UninstallWarn('UNINSTALL_WARNING: Microsoft VSTO deployment removal exit=' + IntToStr(ResultCode) +
          '; ClickOnce/inclusion-list residue may remain, registry cleanup continues.');
    end
    else
      UninstallWarn('UNINSTALL_WARNING: install-vsto-trust.ps1 missing; Microsoft VSTO deployment residue may remain.');
    { Dev-cert cleanup LAST among trust-store writers: VSTOInstaller
      /Uninstall above re-validates signed-manifest trust and can re-add
      the publisher to CurrentUser TrustedPublisher/Root (bec20c4: Root
      was never seeded by the harness yet held the cert after uninstall).
      Files/marker/helper are still present here -- usUninstall runs
      before PerformUninstall deletes them. }
    RemoveDevCertificate();
    RemoveAddinRegistry();
    PreserveOfficeResiliencyState();
    { Installer-owned setup state (RuntimeRecoveryRequested): a stale flag
      left behind would make a later reinstall skip its one recovery
      restart and report repair/diagnose instead. Remove only this key. }
    DeleteRegKeyVerified('Software\OMNIX');

    InstallLog('=== OMNIX uninstall: VSTO deployment, canonical + legacy + duplicate OMNIX registration removed; Office Resiliency preserved ===');
    WritePreManagedEvidence('uninstalled', False, False, False, -1, -1);
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    // Second-chance sweep of the install folder itself. [UninstallDelete]
    // already removes the app folder, but a file created after install (or
    // left by a helper that was still finishing) must not survive
    // uninstall. The app folder is OMNIX's own per-user install directory;
    // settings/logs live separately under localappdata\OMNIX (below).
    // NOTE: never put Inno constants in brace comments -- the closing
    // brace of a constant ends the Pascal comment early (compile abort).
    { Complete removal (Ali, 2026-12-21): uninstall deletes EVERYTHING
      OMNIX created -- program, logs, settings, cache, chat history,
      learning recipes/memory, user skills, tools and old files under
      LocalAppData and Roaming AppData -- with no prompt and no
      keep-settings option. Only the user's own Office documents remain.
      Locked files (Office still holding a log/journal) are retried. }
    WarnIfOfficeReopened();
    Residue := '';
    if not RemoveTreeWithRetry(ExpandConstant('{app}')) then
      Residue := Residue + ExpandConstant('{app}') + #13#10;
    if not RemoveTreeWithRetry(ExpandConstant('{userappdata}') + '\OMNIX') then
      Residue := Residue + ExpandConstant('{userappdata}') + '\OMNIX' + #13#10;
    if not RemoveTreeWithRetry(ExpandConstant('{userprograms}') + '\OMNIX') then
      Residue := Residue + ExpandConstant('{userprograms}') + '\OMNIX' + #13#10;
    TempDir := ExpandConstant('{%TEMP}');
    if (TempDir <> '') and not RemoveTreeWithRetry(TempDir + '\OMNIX') then
      Residue := Residue + TempDir + '\OMNIX' + #13#10;
    { Runtime temp files use Path.GetTempPath() (TMP, then TEMP, then
      USERPROFILE): when TMP differs from TEMP the capture folder lives
      under TMP, so sweep it too. Guarded: an unset TMP must never
      become a root-relative delete. }
    TmpDir := ExpandConstant('{%TMP}');
    if (TmpDir <> '') and (CompareText(TmpDir, TempDir) <> 0) and
       not RemoveTreeWithRetry(TmpDir + '\OMNIX') then
      Residue := Residue + TmpDir + '\OMNIX' + #13#10;
    if not RemoveTreeWithRetry(ExpandConstant('{userprofile}') + '\OMNIX') then
      Residue := Residue + ExpandConstant('{userprofile}') + '\OMNIX' + #13#10;
    { LocalAppData last: InstallLog writes there, so nothing may log
      after this sweep or it recreates the folder. }
    if not RemoveTreeWithRetry(ExpandConstant('{localappdata}') + '\OMNIX') then
      Residue := Residue + ExpandConstant('{localappdata}') + '\OMNIX' + #13#10;
    if Residue <> '' then
      { Locked residue (settings.dat with API keys, history, logs) must
        never be a silent success: tell the user exactly what remains
        so it can be deleted after closing whatever holds it. Silent
        uninstall suppresses the box, as with every other prompt. }
      SuppressibleMsgBox('OMNIX was uninstalled, but these OMNIX folders could not be deleted ' +
        '(a file is still in use). Close Excel, Word and PowerPoint, then delete them manually:' + #13#10#13#10 +
        Residue, mbError, MB_OK, IDOK);
    VerifyUninstallComplete();
  end;
end;
