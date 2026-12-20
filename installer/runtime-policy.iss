// Shared by the production installer and the compiled regression harness.
// 0=ready, 1=restart requested by Microsoft, 2=repair/diagnose, 3=installer failure,
// 4=one recovery restart for an ambiguous success-without-runtime result.
function RuntimeDecision(const ExitCode: Integer; const Verified, RecoveryAlreadyRequested: Boolean): Integer;
begin
  if ExitCode = 3010 then Result := 1
  else if ExitCode <> 0 then Result := 3
  else if Verified then Result := 0
  else if RecoveryAlreadyRequested then Result := 2
  else Result := 4;
end;

// Compatibility gate, mirrored by CompatibilityGate in
// src/OMNIX.Core/Diagnostics/EnvironmentInfo.cs (same numbers, same rules):
// Windows 10/11 (build >= 10240) and Office 2013+ (major >= 15) are hard
// requirements. An older Office next to a supported one only warns.
// 0=allow, 1=allow + warn about older Office, 2=block Windows too old,
// 3=block Office too old, 4=block no Office found. Unknown values fail closed.
function CompatGateDecision(const WindowsBuild, HighestOfficeMajor: Integer;
  const OlderOfficePresent: Boolean): Integer;
begin
  if WindowsBuild < 10240 then Result := 2
  else if HighestOfficeMajor >= 15 then
  begin
    if OlderOfficePresent then Result := 1 else Result := 0;
  end
  else if (HighestOfficeMajor > 0) or OlderOfficePresent then Result := 3
  else Result := 4;
end;

// Major version from a version string ('16.0.17928' -> 16); 0 if unparsable.
function OfficeMajorFromVersion(const Version: String): Integer;
var
  Head: String;
  Dot: Integer;
begin
  Result := 0;
  Head := Trim(Version);
  Dot := Pos('.', Head);
  if Dot > 1 then Head := Copy(Head, 1, Dot - 1);
  Result := StrToIntDef(Head, 0);
  if Result < 0 then Result := 0;
end;

// Major version from an Office install path segment
// ('...\Microsoft Office\root\Office16\EXCEL.EXE' -> 16,
//  '...\Office14\WINWORD.EXE' -> 14); 0 when no OfficeNN segment exists
// (custom install folder: caller must use registry data, never guess).
function OfficeMajorFromPath(const Path: String): Integer;
var
  Rest, Digits: String;
  P, I: Integer;
begin
  Result := 0;
  Rest := '\' + Uppercase(Trim(Path));
  StringChange(Rest, '/', '\');
  while True do
  begin
    P := Pos('\OFFICE', Rest);
    if P = 0 then exit;
    Digits := '';
    I := P + 7;
    while (I <= Length(Rest)) and (Pos(Copy(Rest, I, 1), '0123456789') > 0) do
    begin
      Digits := Digits + Copy(Rest, I, 1);
      I := I + 1;
    end;
    // Digits must end the segment ('Office16\' or trailing 'Office16'),
    // so 'Office16Backup' or 'Microsoft Office' never match.
    if (Digits <> '') and ((I > Length(Rest)) or (Copy(Rest, I, 1) = '\')) then
    begin
      Result := StrToIntDef(Digits, 0);
      exit;
    end;
    Rest := Copy(Rest, P + 7, Length(Rest));
  end;
end;
