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
//  '...\Office14\WINWORD.EXE' -> 14); 0 when the folder directly
// containing the executable is not an OfficeNN segment (custom install
// folder: caller must use registry data, never guess). Only that folder
// (or a trailing OfficeNN folder) is evidence: an ancestor folder merely
// named Office16 -- a user profile, a backup tree -- must not make a
// custom/older install look supported. Mirrors CompatibilityGate in
// src/OMNIX.Core/Diagnostics/EnvironmentInfo.cs.
function OfficeSegmentMajor(const Segment: String): Integer;
var
  Digits: String;
  I: Integer;
begin
  Result := 0;
  if Length(Segment) <= 6 then exit;
  if CompareText(Copy(Segment, 1, 6), 'Office') <> 0 then exit;
  Digits := Copy(Segment, 7, Length(Segment));
  for I := 1 to Length(Digits) do
    if Pos(Copy(Digits, I, 1), '0123456789') = 0 then exit;
  Result := StrToIntDef(Digits, 0);
  if (Result <= 0) or (Result > 30) then Result := 0;
end;

function OfficeMajorFromPath(const Path: String): Integer;
var
  Rest, Segment, Previous: String;
  P: Integer;
begin
  Result := 0;
  Rest := Trim(Path);
  StringChange(Rest, '/', '\');
  while (Length(Rest) > 0) and (Copy(Rest, Length(Rest), 1) = '\') do
    Rest := Copy(Rest, 1, Length(Rest) - 1);
  if Rest = '' then exit;
  // Last segment: a trailing OfficeNN folder is itself the evidence.
  P := Length(Rest);
  while (P > 0) and (Copy(Rest, P, 1) <> '\') do P := P - 1;
  Segment := Copy(Rest, P + 1, Length(Rest));
  Result := OfficeSegmentMajor(Segment);
  if Result > 0 then exit;
  if P <= 1 then exit;
  // Otherwise the folder directly containing the executable decides.
  Rest := Copy(Rest, 1, P - 1);
  P := Length(Rest);
  while (P > 0) and (Copy(Rest, P, 1) <> '\') do P := P - 1;
  Previous := Copy(Rest, P + 1, Length(Rest));
  Result := OfficeSegmentMajor(Previous);
end;
