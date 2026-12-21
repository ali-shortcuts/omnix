# Fail-closed source/build/freshness guard for OMNIX final production evidence.
# Canonical caller: tools/final-production-gate.ps1
#
# This guard is composable: it throws on rejection and returns normally on success. It does not
# call exit, install software, restart Windows, change networking, or alter security settings.

[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$InstallerPath,
    [string]$BoundOfficeEvidenceReport = "$env:LOCALAPPDATA\OMNIX\logs\bound-office-evidence-validation.json",
    [string]$OfficeE2EReport = "$env:LOCALAPPDATA\OMNIX\logs\full-office-e2e.json",
    [string]$LifecycleReport = "$env:USERPROFILE\Documents\OMNIX-Evidence\lifecycle-acceptance.json",
    [string]$ConsumerSecurityReport = "$env:LOCALAPPDATA\OMNIX\logs\consumer-security-acceptance.json",
    [string]$OfficePersistenceReport = "$env:LOCALAPPDATA\OMNIX\logs\real-office-acceptance.json",
    [string]$OfficeUiReport = "$env:LOCALAPPDATA\OMNIX\logs\real-office-ui-acceptance.json",
    [string]$OfficeRestartReport = "$env:LOCALAPPDATA\OMNIX\logs\real-office-restart-acceptance.json",
    [string]$LocalOfflineReport = "$env:LOCALAPPDATA\OMNIX\logs\local-ai-offline-acceptance.json",
    [string]$ProviderReport = "$env:LOCALAPPDATA\OMNIX\logs\provider-acceptance.json",
    [string]$PrivacyReport = ".\build\artifact\privacy-acceptance.json",
    [string]$ExpectedSourceCommit
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$bindingScript = Join-Path $scriptDir 'real-evidence-binding.ps1'
if (-not (Test-Path -LiteralPath $bindingScript -PathType Leaf)) { throw "Evidence binding helper missing: $bindingScript" }
. $bindingScript

function Read-Json([string]$path,[string]$label) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "$label report not found: $path" }
    try { return Get-Content -LiteralPath $path -Raw | ConvertFrom-Json }
    catch { throw "$label report is not valid JSON: $path - $($_.Exception.Message)" }
}
function Add-Errors($target,$items) { foreach ($e in @($items)) { if (-not [string]::IsNullOrWhiteSpace([string]$e)) { $target.Add([string]$e) } } }
function Test-FreshTimestamp($report,[double]$maxAgeHours,[string]$label) {
    $errors = New-Object System.Collections.Generic.List[string]
    $parsed = [DateTime]::MinValue
    if ([string]::IsNullOrWhiteSpace([string]$report.TimestampUtc) -or -not [DateTime]::TryParse([string]$report.TimestampUtc,[ref]$parsed)) { $errors.Add("$label TimestampUtc is missing or invalid."); return $errors }
    $parsed = $parsed.ToUniversalTime(); $now = [DateTime]::UtcNow
    if ($parsed -gt $now.AddMinutes(10)) { $errors.Add("$label TimestampUtc is implausibly in the future.") }
    elseif ($parsed -lt $now.AddHours(-1 * $maxAgeHours)) { $errors.Add("$label evidence is stale; maximum age is $maxAgeHours hours.") }
    return $errors
}

if (-not (Test-Path -LiteralPath $InstallerPath -PathType Leaf)) { throw "Installer not found: $InstallerPath" }
$installer = Get-Item -LiteralPath $InstallerPath
if ($installer.Length -le 0) { throw 'Installer is empty.' }
$installerHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $installer.FullName).Hash.ToLowerInvariant()
$source = Resolve-OmnixSourceCommit -ExplicitSourceCommit $ExpectedSourceCommit

$boundOffice = Read-Json $BoundOfficeEvidenceReport 'Bound Office evidence set'
$office = Read-Json $OfficeE2EReport 'Office E2E'
$persistence = Read-Json $OfficePersistenceReport 'Office persistence'
$ui = Read-Json $OfficeUiReport 'Office UI'
$restart = Read-Json $OfficeRestartReport 'Restart persistence'
$offline = Read-Json $LocalOfflineReport 'Local offline'
$provider = Read-Json $ProviderReport 'Provider'
$privacy = Read-Json $PrivacyReport 'Privacy'
$lifecycle = Read-Json $LifecycleReport 'Lifecycle'
$security = Read-Json $ConsumerSecurityReport 'Consumer security'
$failures = New-Object System.Collections.Generic.List[string]

# The coherent Office evidence-set validator is the final gate's trust anchor for the hashes that
# were independently re-read from the installed payload before real-machine evidence upload.
if ($boundOffice.TestId -ne 'BOUND-OFFICE-EVIDENCE-SET-001') { $failures.Add('Unexpected bound Office evidence-set TestId.') }
if ([int]$boundOffice.EvidenceSchema -lt 2) { $failures.Add('Bound Office evidence-set schema is too old.') }
if (-not [bool]$boundOffice.OverallPass) { $failures.Add('Bound Office evidence-set did not pass.') }
if (-not [bool]$boundOffice.InstalledPayloadValidated) { $failures.Add('Bound Office evidence-set did not validate the installed payload.') }
if ([int]$boundOffice.RequiredReportCount -ne 4 -or [int]$boundOffice.ValidatedReportCount -ne 4) { $failures.Add('Bound Office evidence-set did not validate all four canonical Office reports.') }
if ([int]$boundOffice.FailureCount -ne 0) { $failures.Add('Bound Office evidence-set contains recorded validation failures.') }
if (([string]$boundOffice.SourceCommit).Trim().ToLowerInvariant() -ne $source) { $failures.Add('Bound Office evidence-set is for a different source commit.') }
if (([string]$boundOffice.InstallerSha256).Trim().ToLowerInvariant() -ne $installerHash) { $failures.Add('Bound Office evidence-set is for a different installer.') }
Add-Errors $failures (Test-FreshTimestamp $boundOffice 168 'Bound Office evidence set')

$expectedCore = ([string]$boundOffice.CoreSha256).Trim().ToLowerInvariant()
$expectedIdentity = ([string]$boundOffice.PayloadIdentitySha256).Trim().ToLowerInvariant()
if ($expectedCore -notmatch '^[0-9a-f]{64}$') { $failures.Add('Bound Office evidence-set CoreSha256 is invalid.') }
if ($expectedIdentity -notmatch '^[0-9a-f]{64}$') { $failures.Add('Bound Office evidence-set PayloadIdentitySha256 is invalid.') }

if ($office.TestId -ne 'OFFICE-E2E-REAL-001') { $failures.Add('Unexpected Office E2E TestId.') }
if ([int]$office.EvidenceSchema -lt 5) { $failures.Add('Office E2E evidence schema is too old for build binding.') }
if (-not [bool]$office.OverallPass) { $failures.Add('Office E2E did not pass.') }
if ([string]$office.Installer.Sha256 -ne $installerHash) { $failures.Add('Office E2E installer SHA256 does not match the production candidate.') }
if ($null -eq $office.Installer.HashMatchedExpected -or -not [bool]$office.Installer.HashMatchedExpected) { $failures.Add('Office E2E did not explicitly match the expected installer SHA256.') }

if ($null -eq $office.EvidenceBinding) {
    $failures.Add('Office E2E EvidenceBinding is missing. Use bound-real-acceptance.ps1.')
}
else {
    $officeCore = ([string]$office.EvidenceBinding.CoreSha256).Trim().ToLowerInvariant()
    $officeIdentity = ([string]$office.EvidenceBinding.PayloadIdentitySha256).Trim().ToLowerInvariant()
    if ([int]$office.EvidenceBinding.BindingSchema -lt 2) { $failures.Add('Office E2E binding schema is too old for installed payload identity.') }
    if ($officeCore -notmatch '^[0-9a-f]{64}$') { $failures.Add('Office E2E CoreSha256 is invalid.') }
    if ($officeIdentity -notmatch '^[0-9a-f]{64}$') { $failures.Add('Office E2E PayloadIdentitySha256 is invalid.') }
    if ([string]$office.EvidenceBinding.BuildIdentityTestId -ne 'OMNIX-BUILD-IDENTITY-001') { $failures.Add('Office E2E build identity TestId is missing or invalid.') }
    if (-not [bool]$office.EvidenceBinding.PrimaryAssembliesValidated) { $failures.Add('Office E2E did not validate the primary installed assemblies.') }
    if ($expectedCore -match '^[0-9a-f]{64}$' -and $officeCore -ne $expectedCore) { $failures.Add('Office E2E CoreSha256 does not match the bound installed-payload evidence set.') }
    if ($expectedIdentity -match '^[0-9a-f]{64}$' -and $officeIdentity -ne $expectedIdentity) { $failures.Add('Office E2E PayloadIdentitySha256 does not match the bound installed-payload evidence set.') }
}

if ($lifecycle.TestId -ne 'LIFECYCLE-REAL-002') { $failures.Add('Unexpected lifecycle TestId.') }
if ([int]$lifecycle.EvidenceSchema -lt 4) { $failures.Add('Lifecycle evidence schema is too old for installed payload identity.') }
if (-not [bool]$lifecycle.OverallPass) { $failures.Add('Lifecycle evidence did not pass.') }
if ([string]$lifecycle.InstallerSha256 -ne $installerHash) { $failures.Add('Lifecycle evidence is for a different installer.') }
if (-not [bool]$lifecycle.PayloadIdentityPreservedAcrossRepair) { $failures.Add('Lifecycle evidence did not preserve installed payload identity across repair.') }
if (-not [bool]$lifecycle.PrimaryAssembliesValidatedBeforeAndAfterRepair) { $failures.Add('Lifecycle evidence did not validate all primary assemblies before and after repair.') }

if ($expectedCore -match '^[0-9a-f]{64}$' -and $expectedIdentity -match '^[0-9a-f]{64}$') {
    foreach ($row in @(
        @{Report=$office;Age=168;Label='Office E2E'},
        @{Report=$persistence;Age=168;Label='Office persistence'},
        @{Report=$ui;Age=168;Label='Office UI'},
        @{Report=$restart;Age=168;Label='Windows restart persistence'},
        @{Report=$offline;Age=72;Label='Offline local AI'},
        @{Report=$provider;Age=72;Label='Live provider matrix'},
        @{Report=$lifecycle;Age=168;Label='Lifecycle'}
    )) {
        Add-Errors $failures (Test-OmnixEvidenceBinding -Report $row.Report -ExpectedSourceCommit $source -ExpectedCoreSha256 $expectedCore -ExpectedPayloadIdentitySha256 $expectedIdentity -MaxAgeHours $row.Age -Label $row.Label)
    }
}

# Privacy runtime evidence (schema 2) must be fresh and bound to the exact
# source commit and the exact OMNIX.Core that ships in the candidate; an
# unbound schema 1 report or a report from another build fails closed here,
# before the broader production core re-checks the privacy behaviour itself.
if ($privacy.TestId -ne 'PRIVACY-GATE-RUNTIME-001') { $failures.Add('Unexpected privacy TestId.') }
if ([int]$privacy.EvidenceSchema -lt 2) { $failures.Add('Privacy evidence schema is too old; schema 2 CoreEvidenceBinding is mandatory.') }
if (-not [bool]$privacy.OverallPass) { $failures.Add('Privacy evidence did not pass.') }
if ([int]$privacy.FailureCount -ne 0) { $failures.Add('Privacy evidence contains recorded failures.') }
if ($expectedCore -match '^[0-9a-f]{64}$') {
    Add-Errors $failures (Test-OmnixCoreEvidenceBinding -Report $privacy -ExpectedSourceCommit $source -ExpectedCoreSha256 $expectedCore -MaxAgeHours 72 -Label 'Privacy')
}

if ($security.TestId -ne 'CONSUMER-SECURITY-REAL-001') { $failures.Add('Unexpected consumer-security TestId.') }
if ([string]$security.Installer.Sha256 -ne $installerHash) { $failures.Add('Consumer-security evidence is for a different installer.') }
Add-Errors $failures (Test-FreshTimestamp $security 72 'Consumer security')

if ($failures.Count -gt 0) { throw ('FINAL-EVIDENCE-BINDING-REJECTED: ' + ($failures -join ' | ')) }

[pscustomobject]@{
    TestId = 'FINAL-EVIDENCE-BINDING-GUARD-001'
    SourceCommit = $source
    InstallerSha256 = $installerHash
    CoreSha256 = $expectedCore
    PayloadIdentitySha256 = $expectedIdentity
    BoundOfficeEvidenceSetTestId = [string]$boundOffice.TestId
    BoundOfficeInstalledPayloadValidated = [bool]$boundOffice.InstalledPayloadValidated
    PrimaryAssembliesValidated = $true
    LifecyclePayloadIdentityBound = $true
    OfficeEvidenceMaxAgeHours = 168
    LifecycleEvidenceMaxAgeHours = 168
    ProviderAndOfflineMaxAgeHours = 72
    PrivacyCoreEvidenceBound = $true
    PrivacyEvidenceMaxAgeHours = 72
    ConsumerSecurityMaxAgeHours = 72
    OverallPass = $true
} | ConvertTo-Json -Depth 5
return
