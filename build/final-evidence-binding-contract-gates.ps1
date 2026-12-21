# Anti-drift contract for exact-build/fresh real-machine production evidence.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest

$root=Split-Path -Parent $PSScriptRoot
$files=@{
  Helper=Join-Path $root 'tools\real-evidence-binding.ps1'
  Runner=Join-Path $root 'tools\bound-real-acceptance.ps1'
  Guard=Join-Path $root 'tools\final-production-evidence-binding-guard.ps1'
  Acceptance=Join-Path $root 'tools\final-evidence-binding-guard-acceptance.ps1'
  FinalGate=Join-Path $root 'tools\final-production-gate.ps1'
  Package=Join-Path $root 'build\package.ps1'
  Lifecycle=Join-Path $root 'tools\lifecycle-acceptance.ps1'
  LifecycleCore=Join-Path $root 'tools\lifecycle-core-acceptance.ps1'
  Privacy=Join-Path $root 'tools\privacy-acceptance.ps1'
}
foreach($kv in $files.GetEnumerator()){
  if(-not(Test-Path -LiteralPath $kv.Value -PathType Leaf)){throw "FINAL_EVIDENCE_BINDING_CONTRACT: missing $($kv.Key): $($kv.Value)"}
  $tokens=$null;$errors=$null
  [void][System.Management.Automation.Language.Parser]::ParseFile($kv.Value,[ref]$tokens,[ref]$errors)
  if(@($errors).Count -gt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: PowerShell parse failure in $($kv.Key): $($errors[0].Message)"}
}

$package=Get-Content -LiteralPath $files.Package -Raw -Encoding UTF8
foreach($needle in @('OMNIX-build-identity.json','OMNIX-BUILD-IDENTITY-001','SourceCommit','CoreSha256','ExcelSha256','WordSha256','PowerPointSha256','PAYLOAD_IDENTITY_GUARD')){
  if($package.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: package identity missing '$needle'."}
}

$helper=Get-Content -LiteralPath $files.Helper -Raw -Encoding UTF8
foreach($needle in @('Test-OmnixCoreEvidenceBinding','CoreEvidenceBinding','Read-VerifiedOmnixBuildIdentity','OMNIX-build-identity.json','OMNIX-BUILD-IDENTITY-001','BindingSchema = 2','PayloadIdentitySha256','PrimaryAssembliesValidated','ExcelSha256','WordSha256','PowerPointSha256','TimestampUtc','MaxAgeHours','stale')){
  if($helper.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: helper missing '$needle'."}
}

$runner=Get-Content -LiteralPath $files.Runner -Raw -Encoding UTF8
foreach($needle in @('FullOfficeE2E','LocalOffline','Provider','RestartBefore','RestartAfter','ExpectedInstallerSha256','Save-BoundReport','restart-evidence-binding-state.json','PayloadIdentitySha256','PrimaryAssembliesValidated','StateSchema = 2','& $powershell @args')){
  if($runner.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: canonical runner missing '$needle'."}
}
$runnerTokens=$null;$runnerErrors=$null
$runnerAst=[System.Management.Automation.Language.Parser]::ParseFile($files.Runner,[ref]$runnerTokens,[ref]$runnerErrors)
$startProcessCommands=@($runnerAst.FindAll({param($node) $node -is [System.Management.Automation.Language.CommandAst] -and [string]::Equals($node.GetCommandName(),'Start-Process',[StringComparison]::OrdinalIgnoreCase)},$true))
if($startProcessCommands.Count -gt 0){throw 'FINAL_EVIDENCE_BINDING_CONTRACT: bound real acceptance runner must preserve child argument boundaries and must not execute Start-Process.'}

$lifecycle=Get-Content -LiteralPath $files.Lifecycle -Raw -Encoding UTF8
foreach($needle in @('Baseline','AfterRepair','AfterUninstall','SourceCommit','lifecycle-core-acceptance.ps1')){
  if($lifecycle.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: lifecycle entrypoint missing '$needle'."}
}

$lifecycleCore=Get-Content -LiteralPath $files.LifecycleCore -Raw -Encoding UTF8
foreach($needle in @('EvidenceSchema=4','New-OmnixEvidenceBinding','Compare-InstalledBinding','OMNIX-build-identity.json','PayloadIdentityPreserved','PayloadIdentityPreservedAcrossRepair','PrimaryAssembliesValidatedBeforeAndAfterRepair','EvidenceBinding=$state.EvidenceBinding','OMNIX-BUILD-IDENTITY-001')){
  if($lifecycleCore.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: lifecycle core missing '$needle'."}
}

$guard=Get-Content -LiteralPath $files.Guard -Raw -Encoding UTF8
foreach($needle in @('FINAL-EVIDENCE-BINDING-REJECTED','BOUND-OFFICE-EVIDENCE-SET-001','BoundOfficeEvidenceReport','InstalledPayloadValidated','RequiredReportCount','ValidatedReportCount','Test-OmnixEvidenceBinding','PayloadIdentitySha256','PrimaryAssembliesValidated','Office E2E','Office persistence','Office UI','Windows restart persistence','Offline local AI','Live provider matrix','Lifecycle','PayloadIdentityPreservedAcrossRepair','PrimaryAssembliesValidatedBeforeAndAfterRepair','LifecyclePayloadIdentityBound','PrivacyReport','PRIVACY-GATE-RUNTIME-001','CoreEvidenceBinding','Test-OmnixCoreEvidenceBinding','PrivacyCoreEvidenceBound','Consumer security','168','72')){
  if($guard.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: final binding guard missing '$needle'."}
}
if($guard -match '(?im)^\s*exit\b'){throw 'FINAL_EVIDENCE_BINDING_CONTRACT: composable binding guard must not call exit.'}

$final=Get-Content -LiteralPath $files.FinalGate -Raw -Encoding UTF8
foreach($needle in @('BoundOfficeEvidenceReport','& $bindingGuard','-BoundOfficeEvidenceReport $BoundOfficeEvidenceReport','-PrivacyReport $PrivacyReport','& $taskPaneGuard','PSBoundParameters.Remove','& $impl @PSBoundParameters')){
  if($final.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: canonical final gate missing '$needle'."}
}
$bindingIndex=$final.IndexOf('& $bindingGuard',[StringComparison]::Ordinal);$taskPaneIndex=$final.IndexOf('& $taskPaneGuard',[StringComparison]::Ordinal);$coreIndex=$final.IndexOf('& $impl @PSBoundParameters',[StringComparison]::Ordinal)
if($bindingIndex -lt 0 -or $taskPaneIndex -lt 0 -or $coreIndex -lt 0){throw 'FINAL_EVIDENCE_BINDING_CONTRACT: canonical final gate is missing binding/task-pane/core invocation.'}
if(-not($bindingIndex -lt $taskPaneIndex -and $taskPaneIndex -lt $coreIndex)){throw 'FINAL_EVIDENCE_BINDING_CONTRACT: final gate order must be binding guard -> task-pane guard -> production core.'}

$acceptance=Get-Content -LiteralPath $files.Acceptance -Raw -Encoding UTF8
foreach($needle in @('FINAL-EVIDENCE-BINDING-GUARD-RUNTIME-001','BoundOfficeEvidenceSetRequired','ValidExactBinding','MissingBoundOfficeEvidenceSet','WrongBoundOfficeCore','WrongBoundOfficeIdentity','WrongBoundOfficeInstaller','WrongBoundOfficeSource','StaleBoundOfficeEvidenceSet','BoundOfficePayloadNotValidated','BoundOfficeRecordedFailure','MissingProviderBinding','WrongProviderCore','WrongProviderIdentity','OldBindingSchema','WrongRestartSource','MissingLifecycleBinding','WrongLifecycleIdentity','LifecycleIdentityNotPreserved','OldLifecycleSchema','StaleProvider','FutureOfficeUi','StaleLifecycle','MissingPrivacyReport','MissingPrivacyBinding','OldPrivacySchema','WrongPrivacySource','WrongPrivacyCore','StalePrivacy','FuturePrivacy','PrivacyNotPassed','WrongOfficeInstaller','CallerContinuation')){
  if($acceptance.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: behavior acceptance missing '$needle'."}
}

$privacy=Get-Content -LiteralPath $files.Privacy -Raw -Encoding UTF8
foreach($needle in @('PRIVACY-GATE-RUNTIME-001','EvidenceSchema = 2','TimestampUtc','CoreEvidenceBinding','BindingSchema = 1','Get-OmnixCoreSha256','Resolve-OmnixSourceCommit','real-evidence-binding.ps1')){
  if($privacy.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "FINAL_EVIDENCE_BINDING_CONTRACT: privacy producer missing '$needle'."}
}

Write-Host 'FINAL-EVIDENCE-BINDING-CONTRACT-004: PASS'
