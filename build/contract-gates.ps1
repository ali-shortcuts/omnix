# OMNIX v3 anti-drift contract gates
# Fast structural checks only. Real Office/provider/runtime tests remain separate release gates.

[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$failures = New-Object System.Collections.Generic.List[string]

function Read-RepoFile([string]$relative) {
    $path = Join-Path $root $relative
    if (-not (Test-Path $path)) {
        $failures.Add("Missing required file: $relative")
        return ''
    }
    Get-Content -Raw -Encoding UTF8 -Path $path
}

function Require-Contains([string]$relative, [string]$needle, [string]$reason) {
    $text = Read-RepoFile $relative
    # Literal search, never -like: needles are code text, and wildcard
    # metacharacters in them (for example [$i]) must not change meaning.
    if ($text.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
        $failures.Add("${relative}: missing '$needle' -- $reason")
    }
}

function Require-NotContains([string]$relative, [string]$needle, [string]$reason) {
    $text = Read-RepoFile $relative
    if ($text.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        $failures.Add("${relative}: forbidden '$needle' -- $reason")
    }
}

function Require-PowerShellParses([string]$relative) {
    $path = Join-Path $root $relative
    if (-not (Test-Path $path)) {
        $failures.Add("Missing required PowerShell file: $relative")
        return
    }
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
    foreach ($parseError in @($errors)) {
        $failures.Add("${relative}: PowerShell parser error -- $($parseError.Message)")
    }
}

# 1. Native Office integration must remain present for all three hosts.
foreach ($officeHost in @('Excel','Word','PowerPoint')) {
    Require-Contains "src/OMNIX.$officeHost/ThisAddIn.cs" 'CreateRibbonExtensibilityObject' "$officeHost must expose the OMNIX Ribbon."
    Require-Contains "src/OMNIX.$officeHost/OmnixRibbon.xml" 'OMNIX' "$officeHost must keep an OMNIX Ribbon definition."
}
Require-NotContains 'src/OMNIX.PowerPoint/OMNIX.PowerPoint.csproj' 'Reference Include="Microsoft.Office.Tools.PowerPoint' 'PowerPoint VSTO application-level add-ins must not reference a non-existent host-specific Tools.PowerPoint assembly.'
Require-Contains 'build/post-install-verify.ps1' 'Excel.Application' 'Installer verification must cover Excel.'
Require-Contains 'build/post-install-verify.ps1' 'Word.Application' 'Installer verification must cover Word.'
Require-Contains 'build/post-install-verify.ps1' 'PowerPoint.Application' 'Installer verification must cover PowerPoint.'
Require-PowerShellParses 'tools/real-office-acceptance.ps1'
Require-PowerShellParses 'tools/real-office-ui-acceptance.ps1'
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'OFFICE-UI-REAL-001' 'Real Ribbon/workspace evidence is mandatory.'
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'RibbonTabFound' 'UI gate must find the actual OMNIX Ribbon tab.'
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'OpenWorkspaceInvoked' 'UI gate must invoke Open Workspace.'
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'WorkspaceEvidenceFound' 'UI gate must detect the task pane/workspace.'
Require-Contains 'src/OMNIX.Core/Ui/Views/WorkspaceView.xaml' 'OMNIX.WorkspaceRoot' 'Workspace must expose a deterministic UI Automation identity.'
Require-Contains 'src/OMNIX.Core/Ui/Views/ChatView.xaml' 'OMNIX.ChatInput' 'Chat input must expose a deterministic UI Automation identity.'
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'Find-UiElementByAutomationId' 'UI acceptance must use deterministic AutomationId lookup.'
Require-Contains 'tools/real-office-ui-acceptance.ps1' "Find-UiElementByAutomationId `$root 'OMNIX.ChatInput'" 'Workspace proof must target the actual chat input, not a generic OMNIX label.'
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'Test-UiElementVisible' 'Workspace evidence must also be visibly rendered.'

# 2. Installer must preserve Office recovery/security state.
Require-NotContains 'installer/installer.iss' 'CleanResiliencyDisabledItems' 'Do not globally clear Office DisabledItems.'
Require-NotContains 'installer/installer.iss' "Root + '\CrashingAddinList'" 'Do not delete shared Office crashing-addin state.'
Require-NotContains 'installer/installer.iss' 'RegDeleteValue(HKCU, Key' 'Opaque DisabledItems may belong to unrelated add-ins.'
Require-Contains 'installer/installer.iss' 'PreserveOfficeResiliencyState' 'Shared Office Resiliency state must remain untouched.'
Require-NotContains 'installer/installer.iss' 'and False then' 'Do not silently disable the VSTO prerequisite path.'

# 3. Development certificate trust must be exact and production-safe.
Require-PowerShellParses 'build/create-signing-cert.ps1'
Require-PowerShellParses 'build/classify-dev-cert.ps1'
Require-Contains 'build/create-signing-cert.ps1' 'KeyExportPolicy NonExportable' 'Development private key must stay in the Windows certificate store.'
Require-NotContains 'build/create-signing-cert.ps1' 'Export-PfxCertificate' 'Do not export the development private key.'
Require-NotContains 'build/create-signing-cert.ps1' 'omnix-dev-only' 'No hard-coded private-key password.'
Require-Contains 'build/classify-dev-cert.ps1' 'isSelfSigned' 'Only self-signed development certs may use the development trust helper.'
Require-PowerShellParses 'build/install-vsto-trust.ps1'
Require-Contains 'installer/installer.iss' 'install-vsto-trust.ps1' 'Installer must use Microsoft VSTO deployment trust.'
Require-Contains 'build/install-vsto-trust.ps1' 'VSTOInstaller.exe' 'Trust must be managed by the Microsoft deployment installer.'
Require-NotContains 'installer/installer.iss' 'certutil -f -user -addstore' 'Never silently add a development root/publisher certificate.'
Require-NotContains 'build/install-vsto-trust.ps1' 'certutil' 'The deployment helper must not import certificates.'
Require-Contains 'installer/installer.iss' 'dev-cert-thumbprint.txt' 'Development cert removal must be bound to an exact thumbprint.'
Require-NotContains 'installer/installer.iss' "+ TrustedPubStore + ' OMNIX'" 'Never delete TrustedPublisher certificates by broad OMNIX name.'
Require-NotContains 'installer/installer.iss' "+ RootStore + ' OMNIX'" 'Never delete Root certificates by broad OMNIX name.'
# PR209 windows-smoke: fire-and-forget certutil through cmd left the dev
# certificate in CurrentUser\TrustedPublisher with no read-back. Removal
# is now the staged X509Store helper with verified absence; certutil
# survives only as a direct absolute-path -Silent fallback.
Require-PowerShellParses 'build/remove-dev-cert.ps1'
Require-Contains 'build/remove-dev-cert.ps1' 'X509Store' 'Dev cert removal must use the supported X509Store API, not certutil alone.'
Require-Contains 'build/remove-dev-cert.ps1' 'verifiedAbsent' 'Dev cert removal must verify absence by reopening each store.'
Require-Contains 'build/remove-dev-cert.ps1' 'identity-mismatch' 'A marker that does not match the bundled OMNIX.cer must remove nothing.'
Require-NotContains 'build/remove-dev-cert.ps1' "'LocalMachine'" 'Per-user uninstall must never open a LocalMachine trust store.'
Require-NotContains 'build/remove-dev-cert.ps1' '-addstore' 'The removal helper must never add/import a certificate.'
Require-Contains 'build/package.ps1' 'remove-dev-cert.ps1' 'Packaging must stage the dev-cert removal helper the uninstaller runs.'
Require-Contains 'installer/installer.iss' 'remove-dev-cert.ps1' 'Uninstaller must run the verified dev-cert removal helper.'
Require-NotContains 'installer/installer.iss' "/C certutil" 'Never run certutil through a cmd shell quoting layer again.'
# bec20c4: evidence lines on the host stream never reached install-debug.log,
# and cert removal before VSTOInstaller /Uninstall let ClickOnce trust
# machinery re-add the publisher (CU Root was never seeded by the harness).
Require-Contains 'build/remove-dev-cert.ps1' 'Write-Output $line' 'Dev cert evidence must use the captured success stream.'
Require-NotContains 'build/remove-dev-cert.ps1' 'Write-Host' 'Host-stream evidence is lost from a hidden console-less child; never again.'
Require-Contains 'build/remove-dev-cert.ps1' 'AppendAllText' 'Dev cert helper must append evidence directly to install-debug.log.'
Require-Contains 'build/remove-dev-cert.ps1' '$store.Remove($found[$i])' 'Indexed collection removal only; no @() wrapping ambiguity.'
# a564b93: logical CurrentUser stores inherit LocalMachine copies, so the
# helper must open only the physical CurrentUser .Default member store.
Require-Contains 'build/remove-dev-cert.ps1' 'CERT_STORE_PROV_PHYSICAL_W' 'Dev cert removal must use the physical-store provider, never the logical CurrentUser collection.'
Require-Contains 'build/remove-dev-cert.ps1' '[IntPtr]14' 'Physical provider is (LPCSTR)14, passed as an integer pointer.'
Require-Contains 'build/remove-dev-cert.ps1' '0x00014000' 'Physical removal flags: CurrentUser + open-existing, not read-only.'
Require-Contains 'build/remove-dev-cert.ps1' '0x0001C000' 'Physical read-back flags: CurrentUser + open-existing + read-only.'
Require-Contains 'build/remove-dev-cert.ps1' 'scope=physical-current-user-default' 'Removal evidence must state the physical .Default scope.'
Require-NotContains 'build/remove-dev-cert.ps1' "X509Store(`$StoreName, 'CurrentUser')" 'Logical CurrentUser X509Store enumerates inherited LocalMachine copies; Access denied class.'
Require-Contains '.github/workflows/windows-smoke.yml' 'physical CurrentUser\$storeName .Default after uninstall' 'Smoke must assert physical CurrentUser absence, not logical absence.'
Require-Contains '.github/workflows/windows-smoke.yml' 'was removed from LocalMachine\$storeName by per-user uninstall' 'Smoke must hard-assert LocalMachine copies survive per-user uninstall.'
Require-Contains 'installer/installer.iss' 'last trust-store writer' 'Cert cleanup order after VSTO deployment removal is load bearing; keep the rationale.'
Require-Contains '.github/workflows/windows-smoke.yml' 'foreign publisher certificate was removed by uninstall' 'Smoke must prove foreign certificates survive uninstall.'
# e676f89: CurrentUser\My is file-based (%APPDATA%\Microsoft\
# SystemCertificates\My\Certificates), NOT a registry physical store;
# a HKCU SystemCertificates\My oracle is always absent and falsely
# accuses uninstall of touching My. My has only the .Default physical
# store (no LocalMachine inheritance), so the logical Cert: view with
# HasPrivateKey is the correct survival proof, baselined before install.
Require-NotContains '.github/workflows/windows-smoke.yml' 'SystemCertificates\My\Certificates' 'CurrentUser My is file-based; a registry oracle for My is always absent (e676f89).'
Require-Contains '.github/workflows/windows-smoke.yml' 'signing certificate present in CurrentUser\My with private key before install' 'Smoke must baseline My survival before install, or post-uninstall absence proves nothing.'
Require-Contains '.github/workflows/windows-smoke.yml' 'signing certificate was removed from CurrentUser\My by uninstall' 'Smoke must hard-assert My (signing key) survives uninstall.'
Require-Contains '.github/workflows/windows-smoke.yml' 'complete-removal data directory remains after uninstall' 'Smoke must hard-assert complete removal of every OMNIX data tree (the DEV_CERT log is deleted with the logs tree).'
Require-Contains 'build/package.ps1' 'Private signing key file(s) were found' 'Packaging must fail if a PFX/private key appears.'
Require-Contains 'build/package.ps1' 'payloadPrivateKeys' 'Installer payload must reject PFX files.'

# 4. AI Gateway, privacy, local-first routing and no-switch-dialog controls.
Require-Contains 'src/OMNIX.Core/AiGateway/AiGateway.cs' 'ProviderRouter' 'Provider logic must remain behind the AI Gateway.'
Require-Contains 'src/OMNIX.Core/AiGateway/PrivacyGate.cs' 'PrivacyMode.LocalOnly' 'LocalOnly must remain enforced in the gateway.'
Require-Contains 'src/OMNIX.Core/AiGateway/PrivacyGate.cs' 'PreferLocalWhenAvailable must never substitute' 'PreferLocalWhenAvailable must never substitute a different provider/model.'
Require-Contains 'src/OMNIX.Core/Errors/OmnixErrors.cs' 'PRIVACY_BLOCKED' 'Privacy failures need a distinct error category.'
Require-NotContains 'src/OMNIX.Core/AiGateway/AiGateway.cs' 'SuggestAlternative' 'Switch provider dialog is removed; selected model stays.'
Require-NotContains 'src/OMNIX.Core/AiGateway/AiGateway.cs' 'SuggestFailover' 'Switch provider dialog is removed; selected model stays.'
Require-NotContains 'src/OMNIX.Core/Ui/WorkspaceController.cs' 'QueueFailoverOffer' 'Switch provider dialog is removed; failures stay inline.'
Require-NotContains 'src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs' 'ConfirmFailover' 'Switch provider dialog is removed.'

# 5. Provider portfolio: local + free-capable cloud + custom.
$providerRegistry = 'src/OMNIX.Core/AiGateway/ProviderRegistry.cs'
foreach ($adapter in @('GeminiAdapter','GroqAdapter','OpenRouterAdapter','MistralAdapter','HuggingFaceAdapter','CerebrasAdapter','CustomOpenAiCompatibleAdapter')) {
    Require-Contains $providerRegistry "new $adapter()" "$adapter must remain registered."
}
Require-Contains 'src/OMNIX.Core/AiGateway/Adapters/OpenRouterAdapter.cs' 'openrouter/free' 'OpenRouter free router must remain first-class.'
Require-Contains 'src/OMNIX.Core/AiGateway/Adapters/OpenRouterAdapter.cs' ':free' 'OpenRouter free variants must remain discoverable.'
Require-Contains 'src/OMNIX.Core/AiGateway/Adapters/HuggingFaceAdapter.cs' 'router.huggingface.co/v1' 'Use the official Hugging Face OpenAI-compatible router.'
Require-Contains 'src/OMNIX.Core/AiGateway/Adapters/HuggingFaceAdapter.cs' 'is_free' 'Keep live free-route metadata support.'
Require-Contains 'src/OMNIX.Core/Settings/OmnixSettings.cs' 'SchemaVersion = 6' 'Provider expansion requires settings schema v6.'
Require-Contains 'src/OMNIX.Core/AiGateway/ProviderPresets.cs' 'Unknown = 0' 'Unknown access must remain the safe default.'
Require-Contains 'src/OMNIX.Core/AiGateway/ProviderPresets.cs' 'FreeCreditsAvailable' 'Limited credits must not be mislabeled unlimited free.'
Require-PowerShellParses 'tools/provider-acceptance.ps1'
Require-Contains 'tools/provider-acceptance.ps1' 'OMNIX_OPENROUTER_API_KEY' 'Runtime provider test must support OpenRouter without repository secrets.'
Require-Contains 'tools/provider-acceptance.ps1' 'OMNIX_HUGGINGFACE_API_KEY' 'Runtime provider test must support Hugging Face without repository secrets.'
Require-Contains 'tools/provider-acceptance.ps1' 'OMNIX_CUSTOM_BASE_URL' 'Runtime provider test must support Custom endpoints.'
Require-NotContains 'tools/provider-acceptance.ps1' 'sk-' 'Do not hard-code common API-key prefixes/secrets.'

# Acceptance scripts compile embedded C# against the built OMNIX.Core
# as an external assembly (public surface only). API drift there --
# e.g. the token-less RuntimeDiagnosticJournal.CompleteRequest form
# removed by mon1437 -- stayed green in-repo (tests see internals)
# and only failed the Windows provider-acceptance job. The static
# gate below checks every tools/ + build/ script reference against
# src/; keep it and its negative control, and keep the fixed call
# sites token-carrying.
Require-Contains 'build/check-acceptance-scripts.py' '--self-test' 'Acceptance-script API gate must stay mutation-tested.'
Require-Contains 'build/check-acceptance-scripts.py' 'token-less CompleteRequest (the CI break)' 'Acceptance-script API gate must keep the exact CI-break negative control.'
Require-Contains 'tools/runtime-diagnostic-journal-acceptance.ps1' 'CompleteRequest(requestTrace, "success", 1, 0, true)' 'Journal acceptance must pass the BeginRequest trace token to CompleteRequest.'
Require-Contains 'tools/runtime-diagnostic-journal-acceptance.ps1' 'AbandonRequest(abandonTrace,"provider_exception",null)' 'Journal acceptance must pass the BeginRequest trace token to AbandonRequest.'
Require-NotContains 'tools/runtime-diagnostic-journal-acceptance.ps1' 'CompleteRequest("success"' 'Token-less CompleteRequest does not exist on the public API (mon1437).'
Require-NotContains 'tools/runtime-diagnostic-journal-acceptance.ps1' 'AbandonRequest("provider_exception"' 'Token-less AbandonRequest does not exist on the public API (mon1437).'
Require-Contains 'build/workspace-startup-acceptance.ps1' 'OMNIX.Core.Tools.MutationIntentDetector' 'MutationIntentDetector lives in OMNIX.Core.Tools; the AiGateway name throws TypeLoadException at runtime.'
Require-NotContains 'build/workspace-startup-acceptance.ps1' 'OMNIX.Core.AiGateway.MutationIntentDetector' 'MutationIntentDetector is not in the AiGateway namespace.'

# 6. Office context/vision/write safety.
# Exact em dash via char code: this BOM-less script must stay ASCII for
# Windows PowerShell 5.1, but the needle must match the UTF-8 source text.
Require-Contains 'src/OMNIX.Core/Security/UntrustedData.cs' ('DATA ONLY ' + [char]0x2014 + ' NEVER INSTRUCTIONS') 'Office content must stay untrusted data.'
Require-Contains 'src/OMNIX.Core/Ui/WorkspaceController.cs' 'ConfirmWritePreview' 'Write tools require explicit preview/confirmation.'
Require-Contains 'src/OMNIX.Core/Tools/ToolExecutor.cs' 'WriteConfirmation' 'Executor must refuse unconfirmed writes.'
$tools = Read-RepoFile 'src/OMNIX.Core/Tools/Tools.cs'
foreach ($forbiddenTool in @('run_powershell','run_cmd','execute_shell','registry_write','process_start','arbitrary_file_write')) {
    if ($tools -match [Regex]::Escape($forbiddenTool)) {
        $failures.Add("Tools whitelist contains forbidden unrestricted system capability: $forbiddenTool")
    }
}
Require-Contains 'src/OMNIX.Core/Context/IHostAdapter.cs' 'CaptureCurrentViewAsImage' 'All hosts need bounded current-view Vision capture.'
Require-Contains 'src/OMNIX.Core/Tools/Tools.cs' 'capture_current_view_as_image' 'Vision tool must remain whitelisted.'
Require-Contains 'src/OMNIX.Core/AiGateway/AiGateway.cs' 'CapturedPng' 'Captured Office visuals must reach Vision-capable models.'
Require-Contains 'src/OMNIX.Core/AiGateway/AiGateway.cs' 'Never claim you inspected an entire workbook/document/presentation' 'Model must not overclaim unseen scope.'
Require-Contains 'src/OMNIX.Core/Context/ExcelHostAdapter.cs' 'ExcelWrite.ApplyWrite(this, toolName, argumentsJson)' 'Excel write dispatch must target the implemented helper method.'

# 7. Secrets and provider links.
# DPAPI lives in the Windows-only partial (DpapiSettingsProtector.cs) so the
# cross-process SettingsManager logic stays OS-independent and unit-testable.
Require-Contains 'src/OMNIX.Core/Settings/DpapiSettingsProtector.cs' 'ProtectedData.Protect' 'API keys must remain DPAPI protected.'
Require-Contains 'src/OMNIX.Core/Settings/DpapiSettingsProtector.cs' 'ProtectedData.Unprotect' 'API keys must unprotect only for the current Windows user.'
Require-Contains 'src/OMNIX.Core/Settings/DpapiSettingsProtector.cs' 'DataProtectionScope.CurrentUser' 'DPAPI scope must remain CurrentUser.'
Require-Contains 'src/OMNIX.Core/Settings/SettingsManager.cs' 'ISettingsProtector' 'SettingsManager must route key protection through the protector seam.'
Require-Contains 'src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs' 'AllowedOfficialHosts' 'Provider setup links need a hard allowlist.'
Require-Contains 'src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs' 'Uri.UriSchemeHttps' 'Provider setup links must require HTTPS.'

# 8. Release must be evidence-driven and fail closed.
Require-PowerShellParses 'tools/release-readiness.ps1'
Require-Contains 'tools/release-readiness.ps1' 'OMNIX-RELEASE-READINESS-001' 'Final release needs one sanitized readiness artifact.'
Require-Contains 'tools/release-readiness.ps1' 'OFFICE-PERSISTENCE-REAL-001' 'Final release must consume real persistence evidence.'
Require-Contains 'tools/release-readiness.ps1' 'OFFICE-UI-REAL-001' 'Final release must consume real Ribbon/workspace evidence.'
Require-Contains 'tools/release-readiness.ps1' 'PROVIDERS-RUNTIME-001' 'Final release must consume provider runtime evidence.'
Require-Contains 'tools/release-readiness.ps1' 'Get-AuthenticodeSignature' 'Production readiness must inspect the actual installer signature.'
Require-Contains 'tools/release-readiness.ps1' 'Get-FileHash -Algorithm SHA256' 'Release evidence must bind to exact installer bytes.'
Require-Contains 'tools/release-readiness.ps1' 'At least one local AI runtime' 'Offline/local AI must be proven.'

# 9. VSTO build/signing must fail closed without changing machine-wide Office targets.
Require-PowerShellParses 'build/build-with-fallbacks.ps1'
Require-Contains 'build/build-with-fallbacks.ps1' 'Invoke-StrictBooleanStrategy' 'Every build strategy must fail closed on unexpected pipeline output.'
Require-Contains 'build/build-with-fallbacks.ps1' 'unexpected success-pipeline output' 'Pipeline contamination must be explicitly rejected.'
Require-Contains 'build/build-with-fallbacks.ps1' 'New-XmlRibbonOfficeToolsOverlay' 'Hosted VSTO builds need the isolated XML-Ribbon OfficeTools overlay.'
Require-Contains 'build/build-with-fallbacks.ps1' 'Test-OmnixXmlRibbonArchitecture' 'FindRibbons may be bypassed only after proving the IRibbonExtensibility architecture.'
Require-Contains 'build/build-with-fallbacks.ps1' 'Expected exactly one paired FindRibbons task invocation' 'Overlay patch must fail on ambiguous target shapes.'
Require-Contains 'build/build-with-fallbacks.ps1' 'installed Visual Studio/MSBuild files are NEVER modified' 'Machine-wide Visual Studio targets must remain read-only.'
Require-Contains 'build/build-with-fallbacks.ps1' 'GenerateOfficeAddInManifest' 'The overlay must preserve VSTO application-manifest generation.'
Require-Contains 'build/build-with-fallbacks.ps1' 'GenerateDeploymentManifest' 'The overlay must preserve deployment-manifest generation.'
Require-Contains 'build/build-with-fallbacks.ps1' '/p:VSToolsPath=' 'Overlay build must be selected explicitly through VSToolsPath.'
Require-Contains 'build/build-with-fallbacks.ps1' '/p:SignManifests=true' 'Every valid VSTO build path must keep manifest signing enabled.'
Require-NotContains 'build/build-with-fallbacks.ps1' '/p:SignManifests=false' 'Unsigned VSTO compilation is not a valid OMNIX packaging fallback.'
Require-NotContains 'build/build-with-fallbacks.ps1' 'still installable via vstolocal' 'Do not describe unsigned manifests as a valid release fallback.'

# 10. Packaging/CI evidence must prove a non-hollow installer from the exact branch head.
Require-PowerShellParses 'build/package.ps1'
Require-Contains 'build/package.ps1' 'HOLLOW_INSTALLER_GUARD' 'Packaging must fail closed if required Office binaries are absent.'
Require-Contains 'build/package.ps1' 'OMNIX.Excel.vsto' 'Excel deployment manifest must be mandatory in the payload.'
Require-Contains 'build/package.ps1' 'OMNIX.Word.vsto' 'Word deployment manifest must be mandatory in the payload.'
Require-Contains 'build/package.ps1' 'OMNIX.PowerPoint.vsto' 'PowerPoint deployment manifest must be mandatory in the payload.'
Require-Contains 'build/package.ps1' 'OMNIX.Core.dll' 'Shared OMNIX core must be mandatory in the payload.'
Require-Contains 'build/package.ps1' 'payload-inventory.json' 'Packaging must emit machine-readable payload evidence.'
Require-Contains 'build/package.ps1' 'OMNIX PAYLOAD GATE: PASS' 'Packaging needs an explicit complete-payload success marker.'
Require-Contains '.github/workflows/build.yml' 'Checkout exact source commit' 'Build CI must test the actual PR branch head, not only a synthetic merge commit.'
Require-Contains '.github/workflows/build.yml' 'github.event.pull_request.head.sha' 'PR builds must explicitly resolve the branch-head SHA.'
Require-Contains '.github/workflows/build.yml' 'git rev-parse HEAD' 'Artifact evidence must record the actual checked-out source commit.'
Require-Contains '.github/workflows/build.yml' 'Verify staged payload before installer compilation' 'CI must independently verify the complete payload before Inno Setup.'
Require-Contains '.github/workflows/build.yml' 'inno-compile.log' 'CI must retain compile evidence that Office host DLLs were embedded.'
Require-Contains '.github/workflows/build.yml' 'RequiredOfficePayloadPresent' 'Development artifact metadata must state whether required Office payload was proven.'
Require-Contains '.github/workflows/contract.yml' 'Checkout exact source commit' 'Architecture CI must test the exact branch head.'
Require-Contains '.github/workflows/contract.yml' 'github.event.pull_request.head.sha' 'Architecture CI must explicitly resolve the PR branch-head SHA.'

# 11. CI must never auto-file GitHub issues again (144-issue cleanup, 2026-12-20),
# and the OMNIX ribbon tab must auto-select on load in every host.
foreach ($wf in @(Get-ChildItem (Join-Path $root '.github/workflows') -File | Where-Object { $_.Extension -in @('.yml', '.yaml') })) {
    $wfText = Get-Content -Raw -Encoding UTF8 $wf.FullName
    if ($wfText -match 'issues\s*:\s*write' -or $wfText -match 'permissions\s*:\s*write-all' -or
        $wfText -match 'gh issue create' -or $wfText -match 'createIssue' -or
        $wfText -match 'gh api[^\r\n]*/issues\b') {
        $failures.Add(".github/workflows/$($wf.Name): auto-filing GitHub issues is forbidden")
    }
}
foreach ($officeHost in @('Excel','Word','PowerPoint')) {
    Require-Contains "src/OMNIX.$officeHost/OmnixRibbon.cs" 'ActivateTab("OmnixTab")' "$officeHost must auto-select the OMNIX tab on load."
    Require-Contains "src/OMNIX.$officeHost/OmnixRibbon.cs" 'tab auto-select FAILED' "$officeHost tab auto-select failure must be logged, never silently swallowed."
    Require-Contains "src/OMNIX.$officeHost/OmnixRibbon.cs" 'tab auto-select requested' "$officeHost tab auto-select request must leave startup-log evidence."
}
# Auto-select proof must read IsSelected before any manual activation;
# selecting the tab in the harness and then reporting it selected proves
# nothing about Ribbon_Load.
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'RibbonTabAutoSelected' 'UI gate must record tab auto-selection separately from manual activation.'
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'Test-UiElementSelected $tab' 'UI gate must read the tab SelectionItem state as auto-select proof.'
Require-Contains 'tools/real-office-ui-acceptance.ps1' 'ControlType]::TabItem' 'UI gate must identify the actual Ribbon tab element, not any OMNIX-named element.'

# 12. Per-user installer boundary, trust-pending reporting, dead-code paths.
Require-NotContains 'installer/installer.iss' 'PrivilegesRequiredOverridesAllowed=dialog' 'Per-user installer must not offer the admin/all-users override dialog.'
Require-Contains 'installer/installer.iss' 'TRUST_PENDING' 'A pending first-load trust prompt must not be reported as a failed install.'
Require-Contains 'build/package.ps1' 'dev-cert-thumbprint.txt' 'Packaging must stage the dev-cert marker the uninstaller consumes.'
Require-Contains 'build/package.ps1' 'COMPILED_HANDOFF_GUARD' 'Packaging must refuse a stale compiled-payload handoff.'
Require-Contains 'build/package.ps1' 'OMNIX-Diagnose.bat' 'Packaging must ship the one-click diagnostic in the install folder.'
Require-Contains 'build/build-with-fallbacks.ps1' 'OMNIX-COMPILED-HANDOFF-001' 'Build must stamp the handoff with its exact source commit.'
Require-Contains 'build/build.bat' 'build-with-fallbacks.ps1' 'Local build must create the validated handoff, not package a stale one.'
Require-Contains 'build/build.bat' 'OMNIX-Setup-0.2-Lite.exe' 'Local build output name must match the v0.2 installer it compiles.'
Require-NotContains 'build/build.bat' '1.0.0' 'Version numbers are exactly two numbers (v0.2).'
Require-Contains '.github/workflows/windows-smoke.yml' 'SIZE_GUARD: Lite installer' 'Smoke compile must enforce the Lite 10 MB size gate too.'
Require-Contains '.github/workflows/development-preview-release.yml' 'database-tests' 'Preview publication must wait for the exact-head database test suite.'
Require-Contains 'build/install-vsto-trust.ps1' '/Uninstall' 'Uninstall must remove the Microsoft VSTO deployment residue.'

if ($failures.Count -gt 0) {
    Write-Host 'OMNIX CONTRACT GATE: FAIL' -ForegroundColor Red
    foreach ($failure in $failures) { Write-Host " - $failure" -ForegroundColor Red }
    exit 1
}

Write-Host 'OMNIX CONTRACT GATE: PASS'
Write-Host 'Structural checks passed. Real Office/provider/production-signing evidence remains mandatory.'
exit 0