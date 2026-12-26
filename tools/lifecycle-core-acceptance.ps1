# OMNIX lifecycle core - precise real-machine repair/uninstall evidence.
# Canonical entrypoint is tools/lifecycle-acceptance.ps1.
#
# This implementation fingerprints only the shared Office recovery subtrees OMNIX promises never
# to erase/manipulate: DisabledItems, CrashingAddinList and DoNotDisableAddinList. Other Office
# Resiliency bookkeeping may legitimately change when Office is launched during post-install
# verification and must not create a false release failure.
#
# Lifecycle evidence is also bound to the exact installed OMNIX build identity. Baseline and
# AfterRepair both validate OMNIX-build-identity.json plus Core/Excel/Word/PowerPoint assembly
# hashes. The final uninstall report carries that verified binding after the payload is removed.

[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)]
    [ValidateSet('Baseline','AfterRepair','AfterUninstall')]
    [string]$Phase,
    [string]$InstallerPath,
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\OMNIX",
    [string]$SettingsPath = "$env:LOCALAPPDATA\OMNIX\settings.dat",
    [string]$StatePath = "$env:USERPROFILE\Documents\OMNIX-Evidence\lifecycle-state.json",
    [string]$OutputPath = "$env:USERPROFILE\Documents\OMNIX-Evidence\lifecycle-acceptance.json",
    [string]$SourceCommit
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$stateDir = Split-Path -Parent $StatePath
if ($stateDir) { New-Item -ItemType Directory -Force -Path $stateDir | Out-Null }
$outDir = Split-Path -Parent $OutputPath
if ($outDir) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
$MaintenanceTaskName = 'OMNIX Office Registration Maintenance'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$bindingScript = Join-Path $scriptDir 'real-evidence-binding.ps1'
if (-not (Test-Path -LiteralPath $bindingScript -PathType Leaf)) { throw "Lifecycle evidence binding helper missing: $bindingScript" }
. $bindingScript

function Assert-OfficeClosed {
    $running=@()
    foreach($name in @('EXCEL','WINWORD','POWERPNT')){ if(Get-Process -Name $name -ErrorAction SilentlyContinue){$running+=$name} }
    if($running.Count -gt 0){ throw "Close Excel, Word and PowerPoint before lifecycle acceptance. Running: $($running -join ', ')" }
}

function File-Hash([string]$path){
    if(-not(Test-Path -LiteralPath $path -PathType Leaf)){return $null}
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
}
function Text-Hash([string]$text){
    $sha=[Security.Cryptography.SHA256]::Create()
    try{
        if($null -eq $text){$text=''}
        $bytes=[Text.Encoding]::UTF8.GetBytes($text)
        return ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-','').ToLowerInvariant()
    }finally{$sha.Dispose()}
}
function Stable-Value($v){
    if($null -eq $v){return '<null>'}
    if($v -is [byte[]]){return [Convert]::ToBase64String($v)}
    if($v -is [Array]){$x=@();foreach($i in $v){$x += [string](Stable-Value $i)};return '['+($x -join ',')+']'}
    return [string]$v
}
function Registry-Fingerprint([string]$path){
    if(-not(Test-Path $path)){return [pscustomobject]@{Exists=$false;Sha256=$null;EntryCount=0}}
    $lines=New-Object System.Collections.Generic.List[string]
    $keys=@((Get-Item -Path $path -ErrorAction Stop))+@(Get-ChildItem -Path $path -Recurse -ErrorAction SilentlyContinue)
    foreach($key in ($keys|Sort-Object Name)){
        $lines.Add('K|'+[string]$key.Name)
        try{
            $p=Get-ItemProperty -Path $key.PSPath -ErrorAction Stop
            $names=@($p.PSObject.Properties|Where-Object{$_.Name -notin @('PSPath','PSParentPath','PSChildName','PSDrive','PSProvider')}|Select-Object -ExpandProperty Name|Sort-Object)
            foreach($name in $names){$lines.Add('V|'+$key.Name+'|'+$name+'|'+(Stable-Value $p.$name))}
        }catch{$lines.Add('E|'+[string]$key.Name+'|unreadable')}
    }
    return [pscustomobject]@{Exists=$true;Sha256=(Text-Hash ([string]::Join("`n",$lines)));EntryCount=$lines.Count}
}

function Recovery-Snapshot {
    $rows=@()
    foreach($version in @('16.0','15.0')){
        foreach($officeHostName in @('Excel','Word','PowerPoint')){
            foreach($subtree in @('DisabledItems','CrashingAddinList','DoNotDisableAddinList')){
                $path="HKCU:\Software\Microsoft\Office\$version\$officeHostName\Resiliency\$subtree"
                $fp=Registry-Fingerprint $path
                $rows += [ordered]@{Version=$version;Host=$officeHostName;Subtree=$subtree;Exists=[bool]$fp.Exists;Sha256=$fp.Sha256;EntryCount=[int]$fp.EntryCount}
            }
        }
    }
    return $rows
}
function Compare-Recovery($baseline,$current){
    $errors=New-Object System.Collections.Generic.List[string]
    foreach($b in @($baseline)){
        $c=@($current|Where-Object{$_.Version -eq $b.Version -and $_.Host -eq $b.Host -and $_.Subtree -eq $b.Subtree})|Select-Object -First 1
        if($null -eq $c){$errors.Add("Missing recovery snapshot $($b.Version)/$($b.Host)/$($b.Subtree).");continue}
        if([bool]$c.Exists -ne [bool]$b.Exists){$errors.Add("Office recovery subtree existence changed: $($b.Version)/$($b.Host)/$($b.Subtree).");continue}
        if([bool]$b.Exists -and [string]$c.Sha256 -ne [string]$b.Sha256){$errors.Add("Office recovery subtree fingerprint changed: $($b.Version)/$($b.Host)/$($b.Subtree).")}
    }
    return $errors
}

function Resolve-Manifest([string]$value){
    if([string]::IsNullOrWhiteSpace($value)){return $null}
    try{
        $v=$value.Trim()
        if($v.EndsWith('|vstolocal',[StringComparison]::OrdinalIgnoreCase)){$v=$v.Substring(0,$v.Length-'|vstolocal'.Length)}
        if($v -match '^file:'){$u=New-Object Uri($v);if(-not $u.IsFile){return $null};$v=$u.LocalPath}
        return [Environment]::ExpandEnvironmentVariables($v.Trim('"'))
    }catch{return $null}
}
function Registrations {
    # Canonical versionless key is the registration the installer
    # writes; legacy 16.0/15.0 keys are removed by it. Enumerating
    # only the legacy paths made Baseline/AfterRepair fail on a
    # healthy install and AfterUninstall pass vacuously even when
    # the canonical key survived.
    $rows=@()
    foreach($officeHostName in @('Excel','Word','PowerPoint')){
        foreach($version in @('canonical','16.0','15.0')){
            $path=if($version -eq 'canonical'){"HKCU:\Software\Microsoft\Office\$officeHostName\Addins\OMNIX"}else{"HKCU:\Software\Microsoft\Office\$version\$officeHostName\Addins\OMNIX"}
            if(Test-Path $path){
                # Partial key (missing/non-DWORD value) is exactly
                # the state this evidence exists to catch: record
                # it, never crash StrictMode/cast with no report.
                $p=Get-ItemProperty -Path $path -ErrorAction Stop
                $get={param($n) if($null -ne $p.PSObject.Properties[$n]){$p.$n}else{$null}}
                $lb=& $get 'LoadBehavior'
                $m=Resolve-Manifest ([string](& $get 'Manifest'))
                $rows += [ordered]@{Version=$version;Host=$officeHostName;Exists=$true;LoadBehavior=if($lb -is [int]){$lb}else{-1};ManifestExists=[bool]($m -and (Test-Path -LiteralPath $m -PathType Leaf));FriendlyName=[string](& $get 'FriendlyName')}
            }
        }
    }
    # Duplicate OMNIX.* keys (dual deployment) in canonical,
    # legacy, WOW and HKLM roots: AfterUninstall passed with
    # them present when only the exact OMNIX key was enumerated.
    foreach($officeHostName in @('Excel','Word','PowerPoint')){
        foreach($root in @(
            "HKCU:\Software\Microsoft\Office\$officeHostName\Addins",
            "HKCU:\Software\Microsoft\Office\16.0\$officeHostName\Addins",
            "HKCU:\Software\Microsoft\Office\15.0\$officeHostName\Addins",
            "HKCU:\Software\WOW6432Node\Microsoft\Office\$officeHostName\Addins",
            "HKLM:\SOFTWARE\Microsoft\Office\$officeHostName\Addins",
            "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Office\$officeHostName\Addins")){
            if(-not(Test-Path $root)){continue}
            foreach($child in @(Get-ChildItem -Path $root -ErrorAction Stop)){
                $name=[string]$child.PSChildName
                if($name -eq 'OMNIX' -and $root -notlike '*WOW6432Node*' -and $root -notlike 'HKLM:*'){continue}
                if(-not $name.StartsWith('OMNIX',[StringComparison]::OrdinalIgnoreCase)){continue}
                $rows += [ordered]@{Version='duplicate:'+$root+'\'+$name;Host=$officeHostName;Exists=$true;LoadBehavior=-1;ManifestExists=$false;FriendlyName=''}
            }
        }
    }
    return $rows
}
function Registration-Errors($rows){
    $errors=New-Object System.Collections.Generic.List[string]
    foreach($officeHostName in @('Excel','Word','PowerPoint')){
        $r=@($rows|Where-Object{$_.Host -eq $officeHostName -and $_.Exists})
        if(@($r|Where-Object{$_.Version -eq 'canonical'}).Count -lt 1){$errors.Add("OMNIX canonical registration missing for $officeHostName.");continue}
        foreach($legacy in @($r|Where-Object{$_.Version -ne 'canonical'})){$errors.Add("$officeHostName/$($legacy.Version) legacy/duplicate registration present; installer removes it.")}
        foreach($x in $r){
            if([int]$x.LoadBehavior -ne 3){$errors.Add("$officeHostName/$($x.Version) LoadBehavior is not 3.")}
            if(-not[bool]$x.ManifestExists){$errors.Add("$officeHostName/$($x.Version) manifest target is missing.")}
            if([string]$x.FriendlyName -ne 'OMNIX'){$errors.Add("$officeHostName/$($x.Version) FriendlyName is unexpected.")}
        }
    }
    return $errors
}

function Maintenance-Task-Snapshot {
    try {
        Import-Module ScheduledTasks -ErrorAction Stop
        # Query failure is not absence: SilentlyContinue made
        # AfterUninstall pass while the task survived.
        $task=$null
        try{$task=Get-ScheduledTask -TaskName $MaintenanceTaskName -TaskPath '\' -ErrorAction Stop}
        catch{
            if($_.FullyQualifiedErrorId -notmatch 'CmdletizationQuery_NotFound' -and
               $_.Exception.Message -notmatch 'No MSFT_ScheduledTask objects found'){throw}
        }
        if($null -eq $task){return [ordered]@{Present=$false;Limited=$false;CurrentUser=$false;LogonTrigger=$false;ActionBoundToInstalledScanner=$false}}
        $currentUser=[System.Security.Principal.WindowsIdentity]::GetCurrent().Name
        $actionText=(@($task.Actions|ForEach-Object{([string]$_.Execute)+' '+([string]$_.Arguments)}) -join ' ')
        return [ordered]@{
            Present=$true
            Limited=([string]$task.Principal.RunLevel -eq 'Limited')
            CurrentUser=[string]::Equals([string]$task.Principal.UserId,$currentUser,[StringComparison]::OrdinalIgnoreCase)
            LogonTrigger=(@($task.Triggers|Where-Object{$_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' -and [bool]$_.Enabled -and [string]::Equals([string]$_.UserId,$currentUser,[StringComparison]::OrdinalIgnoreCase)}).Count -gt 0)
            ActionBoundToInstalledScanner=(($actionText -match [Regex]::Escape('office-registration-maintenance.ps1')) -and ($actionText -match [Regex]::Escape($InstallDir)))
        }
    }catch{
        # Fail closed: an unreadable task state is Present=unknown
        # evidence, never a clean AfterUninstall pass.
        return [ordered]@{Present=$true;Limited=$false;CurrentUser=$false;LogonTrigger=$false;ActionBoundToInstalledScanner=$false;QueryError=$_.Exception.Message}
    }
}
function Maintenance-Task-Errors($snapshot,[bool]$ShouldExist){
    $errors=New-Object System.Collections.Generic.List[string]
    if($ShouldExist){
        if(-not[bool]$snapshot.Present){$errors.Add('OMNIX Office registration maintenance task is missing.');return $errors}
        if(-not[bool]$snapshot.Limited){$errors.Add('OMNIX maintenance task is not limited privilege.')}
        if(-not[bool]$snapshot.CurrentUser){$errors.Add('OMNIX maintenance task is not scoped to the current user.')}
        if(-not[bool]$snapshot.LogonTrigger){$errors.Add('OMNIX maintenance task has no user-logon trigger.')}
        if(-not[bool]$snapshot.ActionBoundToInstalledScanner){$errors.Add('OMNIX maintenance task action is not bound to the installed scanner.')}
    }elseif([bool]$snapshot.Present){
        $errors.Add('OMNIX Office registration maintenance task remains after uninstall.')
    }
    return $errors
}

function Dev-Thumb {
    $p=Join-Path $InstallDir 'dev-cert-thumbprint.txt'
    if(-not(Test-Path -LiteralPath $p -PathType Leaf)){return $null}
    try{$t=(Get-Content -LiteralPath $p -Raw).Trim().Replace(' ','');if($t -match '^[0-9A-Fa-f]{40,64}$'){return $t.ToUpperInvariant()}}catch{}
    return $null
}
function Cert-Present([string]$store,[string]$thumb){if([string]::IsNullOrWhiteSpace($thumb)){return $false};return [bool](Test-Path -LiteralPath "Cert:\CurrentUser\$store\$thumb")}

function Snapshot {
    $thumb=Dev-Thumb
    return [ordered]@{
        CapturedUtc=(Get-Date).ToUniversalTime().ToString('o')
        InstallDirExists=[bool](Test-Path -LiteralPath $InstallDir -PathType Container)
        CoreExists=[bool](Test-Path -LiteralPath (Join-Path $InstallDir 'OMNIX.Core.dll') -PathType Leaf)
        CoreSha256=(File-Hash (Join-Path $InstallDir 'OMNIX.Core.dll'))
        SettingsExists=[bool](Test-Path -LiteralPath $SettingsPath -PathType Leaf)
        SettingsSha256=(File-Hash $SettingsPath)
        Registrations=@(Registrations)
        MaintenanceTask=(Maintenance-Task-Snapshot)
        SharedRecoveryState=@(Recovery-Snapshot)
        DevelopmentCertThumbprint=$thumb
        DevelopmentCertTrustedPublisherPresent=[bool](Cert-Present 'TrustedPublisher' $thumb)
        DevelopmentCertRootPresent=[bool](Cert-Present 'Root' $thumb)
    }
}

function Get-InstalledBinding([string]$expectedSource){
    $corePath=Join-Path $InstallDir 'OMNIX.Core.dll'
    return New-OmnixEvidenceBinding -CorePath $corePath -SourceCommit $expectedSource
}

function Compare-InstalledBinding($expected,$actual){
    $errors=New-Object System.Collections.Generic.List[string]
    if($null -eq $expected){$errors.Add('Baseline EvidenceBinding is missing.');return $errors}
    if($null -eq $actual){$errors.Add('AfterRepair EvidenceBinding is missing.');return $errors}
    if([int]$expected.BindingSchema -lt 2 -or [int]$actual.BindingSchema -lt 2){$errors.Add('Lifecycle EvidenceBinding schema is too old.')}
    if([string]$expected.SourceCommit -ne [string]$actual.SourceCommit){$errors.Add('Installed payload source commit changed during same-build repair.')}
    if([string]$expected.CoreSha256 -ne [string]$actual.CoreSha256){$errors.Add('Installed Core hash changed during same-build repair.')}
    if([string]$expected.PayloadIdentitySha256 -ne [string]$actual.PayloadIdentitySha256){$errors.Add('Installed payload identity changed during same-build repair.')}
    if([string]$expected.BuildIdentityTestId -ne 'OMNIX-BUILD-IDENTITY-001' -or [string]$actual.BuildIdentityTestId -ne 'OMNIX-BUILD-IDENTITY-001'){$errors.Add('Lifecycle build identity TestId is invalid.')}
    if(-not[bool]$expected.PrimaryAssembliesValidated -or -not[bool]$actual.PrimaryAssembliesValidated){$errors.Add('Lifecycle did not validate all primary OMNIX assemblies before and after repair.')}
    return $errors
}

Assert-OfficeClosed

if($Phase -eq 'Baseline'){
    if([string]::IsNullOrWhiteSpace($InstallerPath)){throw 'Baseline requires -InstallerPath so lifecycle evidence is bound to the exact repair/uninstall candidate.'}
    if(-not(Test-Path -LiteralPath $InstallerPath -PathType Leaf)){throw "Installer not found: $InstallerPath"}
    $installer=Get-Item -LiteralPath $InstallerPath
    if($installer.Length -lt 1MB){throw 'Installer is unexpectedly small.'}
    $installerHash=File-Hash $installer.FullName
    $binding=Get-InstalledBinding $SourceCommit
    $snap=Snapshot
    $errors=New-Object System.Collections.Generic.List[string]
    if(-not $snap.CoreExists){$errors.Add('OMNIX.Core.dll is not installed.')}
    if(-not $snap.SettingsExists){$errors.Add('settings.dat does not exist; save OMNIX settings before baseline.')}
    if([int]$binding.BindingSchema -lt 2){$errors.Add('Baseline installed payload binding schema is too old.')}
    if(-not[bool]$binding.PrimaryAssembliesValidated){$errors.Add('Baseline did not validate all primary installed OMNIX assemblies.')}
    foreach($e in @(Registration-Errors $snap.Registrations)){$errors.Add([string]$e)}
    foreach($e in @(Maintenance-Task-Errors $snap.MaintenanceTask $true)){$errors.Add([string]$e)}
    $pass=($errors.Count -eq 0)
    $state=[ordered]@{
        TestId='LIFECYCLE-REAL-002';EvidenceSchema=4;InstallerFileName=$installer.Name;InstallerSha256=$installerHash
        EvidenceBinding=$binding;BaselinePass=$pass;Baseline=$snap;Repair=$null;Uninstall=$null
    }
    $state|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $StatePath -Encoding UTF8
    $report=[ordered]@{
        TestId='LIFECYCLE-REAL-002';EvidenceSchema=4;Phase='Baseline';TimestampUtc=(Get-Date).ToUniversalTime().ToString('o')
        InstallerSha256=$installerHash;EvidenceBinding=$binding;FailureCount=$errors.Count;Failures=@($errors);BaselinePass=$pass
        PrimaryAssembliesValidated=[bool]$binding.PrimaryAssembliesValidated
        MaintenanceTaskHealthy=[bool]($snap.MaintenanceTask.Present -and $snap.MaintenanceTask.Limited -and $snap.MaintenanceTask.CurrentUser -and $snap.MaintenanceTask.LogonTrigger -and $snap.MaintenanceTask.ActionBoundToInstalledScanner)
        RepairPass=$false;UninstallPass=$false;OverallPass=$false
        NextAction='Run this exact authorized installer normally, then run -Phase AfterRepair.'
    }
    $report|ConvertTo-Json -Depth 9|Set-Content -LiteralPath $OutputPath -Encoding UTF8;$report|ConvertTo-Json -Depth 9
    if(-not $pass){exit 1};exit 0
}

if(-not(Test-Path -LiteralPath $StatePath -PathType Leaf)){throw 'Lifecycle baseline state not found. Run Baseline first.'}
$state=Get-Content -LiteralPath $StatePath -Raw|ConvertFrom-Json
if($state.TestId -ne 'LIFECYCLE-REAL-002' -or [int]$state.EvidenceSchema -lt 4 -or -not[bool]$state.BaselinePass -or $null -eq $state.EvidenceBinding){throw 'Lifecycle baseline is invalid, too old, unbound, or did not pass.'}
$baseline=$state.Baseline
$current=Snapshot
$errors=New-Object System.Collections.Generic.List[string]
$expectedSource=[string]$state.EvidenceBinding.SourceCommit
if(-not[string]::IsNullOrWhiteSpace($SourceCommit)){
    $requestedSource=$SourceCommit.Trim().ToLowerInvariant()
    if($requestedSource -ne $expectedSource){$errors.Add('Explicit SourceCommit does not match the lifecycle baseline source commit.')}
}

if($Phase -eq 'AfterRepair'){
    $repairBinding=$null
    try{$repairBinding=Get-InstalledBinding $expectedSource}catch{$errors.Add('Installed payload identity validation failed after repair: '+[string]$_.Exception.Message)}
    if($null -ne $repairBinding){foreach($e in @(Compare-InstalledBinding $state.EvidenceBinding $repairBinding)){$errors.Add([string]$e)}}
    if(-not$current.CoreExists){$errors.Add('OMNIX.Core.dll missing after repair.')}
    if([string]$current.CoreSha256 -ne [string]$baseline.CoreSha256){$errors.Add('Installed OMNIX.Core.dll changed during same-build repair; exact-build repair is not proven.')}
    if(-not$current.SettingsExists -or [string]$current.SettingsSha256 -ne [string]$baseline.SettingsSha256){$errors.Add('settings.dat was not preserved exactly across repair.')}
    foreach($e in @(Compare-Recovery $baseline.SharedRecoveryState $current.SharedRecoveryState)){$errors.Add([string]$e)}
    foreach($e in @(Registration-Errors $current.Registrations)){$errors.Add([string]$e)}
    foreach($e in @(Maintenance-Task-Errors $current.MaintenanceTask $true)){$errors.Add([string]$e)}
    $baselineThumb=[string]$baseline.DevelopmentCertThumbprint
    if(-not[string]::IsNullOrWhiteSpace($baselineThumb)){
        if([string]$current.DevelopmentCertThumbprint -ne $baselineThumb){$errors.Add('Development certificate thumbprint changed during same-build repair.')}
        if(-not(Cert-Present 'TrustedPublisher' $baselineThumb) -or -not(Cert-Present 'Root' $baselineThumb)){$errors.Add('Expected development trust certificate is not present after repair.')}
    }
    $taskHealthy=(@(Maintenance-Task-Errors $current.MaintenanceTask $true).Count -eq 0)
    $identityPreserved=($null -ne $repairBinding -and @(Compare-InstalledBinding $state.EvidenceBinding $repairBinding).Count -eq 0)
    $pass=($errors.Count -eq 0)
    $state.Repair=[ordered]@{
        Pass=$pass;SettingsPreserved=($current.SettingsSha256 -eq $baseline.SettingsSha256);CorePreserved=($current.CoreSha256 -eq $baseline.CoreSha256)
        PayloadIdentityPreserved=$identityPreserved;EvidenceBinding=$repairBinding
        SharedRecoveryStatePreserved=(@(Compare-Recovery $baseline.SharedRecoveryState $current.SharedRecoveryState).Count -eq 0)
        RegistrationHealthy=(@(Registration-Errors $current.Registrations).Count -eq 0);MaintenanceTaskHealthy=$taskHealthy
    }
    $state|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $StatePath -Encoding UTF8
    $report=[ordered]@{
        TestId='LIFECYCLE-REAL-002';EvidenceSchema=4;Phase='AfterRepair';TimestampUtc=(Get-Date).ToUniversalTime().ToString('o')
        InstallerSha256=[string]$state.InstallerSha256;EvidenceBinding=$repairBinding;FailureCount=$errors.Count;Failures=@($errors)
        BaselinePass=$true;RepairPass=$pass;PayloadIdentityPreservedAcrossRepair=$identityPreserved
        PrimaryAssembliesValidatedAfterRepair=[bool]($null -ne $repairBinding -and [bool]$repairBinding.PrimaryAssembliesValidated)
        MaintenanceTaskHealthyAfterRepair=$taskHealthy;UninstallPass=$false;OverallPass=$false
        NextAction='Uninstall OMNIX normally (complete removal, no prompt), then run -Phase AfterUninstall.'
    }
    $report|ConvertTo-Json -Depth 9|Set-Content -LiteralPath $OutputPath -Encoding UTF8;$report|ConvertTo-Json -Depth 9
    if(-not$pass){exit 1};exit 0
}

if($null -eq $state.Repair -or -not[bool]$state.Repair.Pass){$errors.Add('Passing AfterRepair evidence is required before AfterUninstall.')}
if($null -eq $state.Repair.EvidenceBinding -or -not[bool]$state.Repair.PayloadIdentityPreserved){$errors.Add('Passing payload-identity preservation evidence is required before AfterUninstall.')}
if($current.InstallDirExists -or $current.CoreExists){$errors.Add('OMNIX application payload remains after uninstall.')}
if($current.SettingsExists){$errors.Add('settings.dat must be removed by complete uninstall.')}
if(@($current.Registrations).Count -ne 0){$errors.Add('OMNIX Office registration remains after uninstall.')}
foreach($e in @(Maintenance-Task-Errors $current.MaintenanceTask $false)){$errors.Add([string]$e)}
foreach($e in @(Compare-Recovery $baseline.SharedRecoveryState $current.SharedRecoveryState)){$errors.Add([string]$e)}
$thumb=[string]$baseline.DevelopmentCertThumbprint
$certRemoved=$true
if(-not[string]::IsNullOrWhiteSpace($thumb)){
    if(Cert-Present 'TrustedPublisher' $thumb){$errors.Add('OMNIX development certificate remains in TrustedPublisher.');$certRemoved=$false}
    if(Cert-Present 'Root' $thumb){$errors.Add('OMNIX development certificate remains in Root.');$certRemoved=$false}
}
$taskRemoved=(-not[bool]$current.MaintenanceTask.Present)
$pass=($errors.Count -eq 0)
$state.Uninstall=[ordered]@{
    Pass=$pass;SettingsRemoved=(-not$current.SettingsExists);SettingsPreserved=($current.SettingsExists -and $current.SettingsSha256 -eq $baseline.SettingsSha256)
    RegistrationRemoved=(@($current.Registrations).Count -eq 0);MaintenanceTaskRemoved=$taskRemoved
    PayloadRemoved=(-not$current.InstallDirExists -and -not$current.CoreExists)
    SharedRecoveryStatePreserved=(@(Compare-Recovery $baseline.SharedRecoveryState $current.SharedRecoveryState).Count -eq 0)
    DevelopmentCertificateRemoved=$certRemoved
}
$state|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $StatePath -Encoding UTF8
$report=[ordered]@{
    TestId='LIFECYCLE-REAL-002';EvidenceSchema=4;Phase='AfterUninstall';TimestampUtc=(Get-Date).ToUniversalTime().ToString('o')
    InstallerSha256=[string]$state.InstallerSha256;EvidenceBinding=$state.EvidenceBinding
    FailureCount=$errors.Count;Failures=@($errors);BaselinePass=[bool]$state.BaselinePass;RepairPass=[bool]$state.Repair.Pass
    PayloadIdentityPreservedAcrossRepair=[bool]$state.Repair.PayloadIdentityPreserved
    PrimaryAssembliesValidatedBeforeAndAfterRepair=[bool]([bool]$state.EvidenceBinding.PrimaryAssembliesValidated -and [bool]$state.Repair.EvidenceBinding.PrimaryAssembliesValidated)
    SettingsPreservedAcrossRepair=[bool]$state.Repair.SettingsPreserved;CorePreservedAcrossRepair=[bool]$state.Repair.CorePreserved
    SharedOfficeRecoveryStatePreservedAcrossRepair=[bool]$state.Repair.SharedRecoveryStatePreserved
    RegistrationHealthyAfterRepair=[bool]$state.Repair.RegistrationHealthy;MaintenanceTaskHealthyAfterRepair=[bool]$state.Repair.MaintenanceTaskHealthy
    UninstallPass=$pass;SettingsRemovedAcrossUninstall=[bool]$state.Uninstall.SettingsRemoved;SettingsPreservedAcrossUninstall=[bool]$state.Uninstall.SettingsPreserved
    OmnixRegistrationRemoved=[bool]$state.Uninstall.RegistrationRemoved;MaintenanceTaskRemoved=[bool]$state.Uninstall.MaintenanceTaskRemoved
    AppPayloadRemoved=[bool]$state.Uninstall.PayloadRemoved;SharedOfficeRecoveryStatePreservedAcrossUninstall=[bool]$state.Uninstall.SharedRecoveryStatePreserved
    DevelopmentCertificateRemoved=[bool]$state.Uninstall.DevelopmentCertificateRemoved
    OverallPass=[bool]([bool]$state.BaselinePass -and [bool]$state.Repair.Pass -and [bool]$state.Repair.PayloadIdentityPreserved -and $pass)
    Privacy='Hash-only evidence. No settings/API-key contents or raw Office recovery values are copied to the report.'
    Safety='Read-only registry/certificate/task/build-identity snapshots. User performs supported installer/uninstaller actions explicitly.'
}
$report|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $OutputPath -Encoding UTF8;$report|ConvertTo-Json -Depth 10
if(-not$report.OverallPass){exit 1};exit 0
