[CmdletBinding()]
param(
    [string]$CorePath = '.\src\OMNIX.Core\bin\Release\OMNIX.Core.dll',
    [string]$OutputPath = '.\build\artifact\provider-diagnostics-acceptance.json'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$core = (Resolve-Path -LiteralPath $CorePath).Path
$dependency = Join-Path (Split-Path -Parent $core) 'Newtonsoft.Json.dll'
if (Test-Path $dependency) { [void][Reflection.Assembly]::LoadFrom($dependency) }
[void][Reflection.Assembly]::LoadFrom($core)

# Exercises the compiled production diagnostic path (the single
# Detect models / Test model(s) flow) with deterministic adapters via
# the adapter-injected private cores. No cloud request, API key or
# Office application is involved.
$source = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Adapters;
using OMNIX.Core.Errors;
using OMNIX.Core.Settings;

public sealed class DiagnosticAdapter : IProviderAdapter
{
    public ProviderInfo Info { get; private set; }
    public int Sends;
    public int CatalogReads;
    public bool Empty;
    public bool TextOnly;
    public bool FailAuth;
    public bool CatalogWorks;
    public bool CatalogAuthFailure;
    public bool CatalogNotFound;
    public ChatRequest Request;
    public ProviderCredentials Credentials;
    public DiagnosticAdapter(ProviderKind kind)
    { Info = new ProviderInfo { Id = "diagnostic-fixture", DisplayName = "Diagnostic fixture", Kind = kind }; }
    public void Configure(ProviderCredentials credentials) { Credentials = credentials; }
    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        CatalogReads++;
        ct.ThrowIfCancellationRequested();
        if (CatalogAuthFailure)
            throw OmnixException.Auth("Provider=Diagnostic; HTTP=401; category=authentication_failed; provider_response_body=REDACTED");
        if (CatalogNotFound)
            throw OmnixException.Model("Provider=Diagnostic; HTTP=404; category=model_or_endpoint_not_found; provider_response_body=REDACTED");
        if (!CatalogWorks)
            throw new InvalidOperationException("This server has no model catalog.");
        return Task.FromResult((IReadOnlyList<string>)new List<string> { "model-a", "model-b" });
    }
    public Task<bool> TestConnectionAsync(CancellationToken ct)
    { throw new InvalidOperationException("Legacy catalog test must not run."); }
    public bool SupportsVisionNow() { return false; }
    public Task<ChatResponse> SendAsync(ChatRequest request, Action<string> delta, CancellationToken ct)
    {
        Sends++; Request = request;
        ct.ThrowIfCancellationRequested();
        if (FailAuth) throw OmnixException.Auth("Synthetic authentication failure.");
        if (Empty) return Task.FromResult(new ChatResponse { Text = "   " });
        if (TextOnly) return Task.FromResult(new ChatResponse { Text = "OK" });
        // Answer the one probe with the text-protocol tool block the
        // prompt itself offers when native calling is unavailable.
        return Task.FromResult(new ChatResponse
        {
            Text = "<tool_call>omnix_tool {\"tool\":\"read_office_access\",\"args\":{}}</tool_call>"
        });
    }
}

public static class ProviderDiagnosticsHarness
{
    // Pin parameter types: DetectModelsCoreAsync has 3-arg and
    // 4-arg overloads; name-only GetMethod throws
    // AmbiguousMatchException in this static initializer.
    private static readonly MethodInfo DetectCore = typeof(ProviderDiagnostics).GetMethod(
        "DetectModelsCoreAsync", BindingFlags.Static | BindingFlags.NonPublic,
        null, new[] { typeof(IProviderAdapter), typeof(ProviderCredentials),
            typeof(CancellationToken) }, null);
    private static readonly MethodInfo ProbeCore = typeof(ProviderDiagnostics).GetMethod(
        "ProbeModelCoreAsync", BindingFlags.Static | BindingFlags.NonPublic);

    private static ConnectionTestResult Detect(DiagnosticAdapter adapter, ProviderCredentials credentials)
    {
        return ((Task<ConnectionTestResult>)DetectCore.Invoke(
            null, new object[] { adapter, credentials, CancellationToken.None }))
            .GetAwaiter().GetResult();
    }

    private static ModelVerificationResult Probe(DiagnosticAdapter adapter, string model, CancellationToken ct)
    {
        return ((Task<ModelVerificationResult>)ProbeCore.Invoke(
            null, new object[] { adapter, new ProviderCredentials(), model, ct }))
            .GetAwaiter().GetResult();
    }

    public static Dictionary<string, bool> Run()
    {
        var checks = new Dictionary<string, bool>();
        var settings = SettingsManager.Instance.Settings;
        var oldPrivacy = settings.Privacy;
        try
        {
            settings.Privacy = PrivacyMode.CloudAllowed;
            var adapter = new DiagnosticAdapter(ProviderKind.Cloud);
            var probe = Probe(adapter, "private/manual-model", CancellationToken.None);
            checks["ManualModelWorksWithoutCatalog"] = probe.Working &&
                probe.ToolTransport == "text-fallback" &&
                adapter.Sends == 1 && adapter.CatalogReads == 0 &&
                adapter.Credentials.Model == "private/manual-model";
            checks["ProbeContainsOnlySyntheticText"] = adapter.Request.History == null &&
                adapter.Request.UseNativeTools &&
                adapter.Request.SystemPrompt != null &&
                adapter.Request.SystemPrompt.IndexOf("OMNIX PROVIDER CAPABILITY TEST", StringComparison.Ordinal) >= 0 &&
                adapter.Request.UserTurn.Text == "Run the safe OMNIX read_office_access capability probe now." &&
                !adapter.Request.UserTurn.HasImages && !adapter.Request.HasImages;

            adapter = new DiagnosticAdapter(ProviderKind.Cloud) { TextOnly = true };
            probe = Probe(adapter, "manual-model", CancellationToken.None);
            checks["TextOnlyIsNotWorking"] = probe.State == ModelVerificationState.TextOnly &&
                !probe.Working && !probe.ToolCallingVerified && adapter.Sends == 1;

            adapter = new DiagnosticAdapter(ProviderKind.Cloud) { Empty = true };
            probe = Probe(adapter, "manual-model", CancellationToken.None);
            checks["EmptyResponseFails"] = probe.State == ModelVerificationState.Incompatible &&
                probe.ErrorCategory == ErrorCode.PROVIDER_ERROR.ToString() && !probe.Working;

            adapter = new DiagnosticAdapter(ProviderKind.Cloud) { FailAuth = true };
            probe = Probe(adapter, "manual-model", CancellationToken.None);
            checks["AuthFailurePreserved"] = probe.State == ModelVerificationState.AccessDenied &&
                probe.ErrorCategory == ErrorCode.AUTH_ERROR.ToString();

            settings.Privacy = PrivacyMode.LocalOnly;
            adapter = new DiagnosticAdapter(ProviderKind.Cloud);
            probe = Probe(adapter, "manual-model", CancellationToken.None);
            checks["LocalOnlyBlocksCloudBeforeSend"] =
                probe.State == ModelVerificationState.PrivacyBlocked && adapter.Sends == 0;

            adapter = new DiagnosticAdapter(ProviderKind.Local);
            probe = Probe(adapter, "manual-model", CancellationToken.None);
            checks["LocalOnlyAllowsLocalTest"] = probe.Working && adapter.Sends == 1;

            // The explicit Test model(s) action is the consent; Ask mode
            // must not add a document-consent prompt to a document-free
            // synthetic probe.
            settings.Privacy = PrivacyMode.AskBeforeSending;
            adapter = new DiagnosticAdapter(ProviderKind.Cloud);
            probe = Probe(adapter, "manual-model", CancellationToken.None);
            checks["ExplicitDiagnosticDoesNotAskDocumentConsent"] = probe.Working &&
                adapter.Sends == 1 && adapter.Request.History == null && !adapter.Request.HasImages;

            settings.Privacy = PrivacyMode.CloudAllowed;
            adapter = new DiagnosticAdapter(ProviderKind.Cloud) { CatalogWorks = true };
            var connection = Detect(adapter, new ProviderCredentials { Model = "must-not-be-used" });
            checks["ConnectionTestDoesNotSendInference"] = connection.State == ConnectionTestState.Connected &&
                connection.ModelCount == 2 && connection.CatalogAvailable &&
                adapter.CatalogReads == 1 && adapter.Sends == 0 &&
                adapter.Credentials != null && string.IsNullOrEmpty(adapter.Credentials.Model);

            adapter = new DiagnosticAdapter(ProviderKind.Cloud) { CatalogAuthFailure = true };
            connection = Detect(adapter, new ProviderCredentials());
            checks["ConnectionAuthFailureClassified"] = connection.State == ConnectionTestState.AuthenticationFailed &&
                connection.EndpointReachable && !connection.CatalogAvailable &&
                connection.BlocksModelProbes && adapter.Sends == 0;

            adapter = new DiagnosticAdapter(ProviderKind.Cloud) { CatalogNotFound = true };
            connection = Detect(adapter, new ProviderCredentials());
            checks["ConnectionCatalog404SeparatedFromModelTest"] =
                connection.State == ConnectionTestState.CatalogUnavailable &&
                connection.EndpointReachable && !connection.CatalogAvailable &&
                !connection.BlocksModelProbes && adapter.Sends == 0;

            settings.Privacy = PrivacyMode.LocalOnly;
            adapter = new DiagnosticAdapter(ProviderKind.Cloud) { CatalogWorks = true };
            connection = Detect(adapter, new ProviderCredentials());
            checks["ExplicitDiagnosticRespectsLocalOnly"] =
                connection.State == ConnectionTestState.PrivacyBlocked &&
                adapter.CatalogReads == 0 && adapter.Sends == 0;
            settings.Privacy = PrivacyMode.AskBeforeSending;

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                adapter = new DiagnosticAdapter(ProviderKind.Local);
                try { Probe(adapter, "manual-model", cts.Token); checks["CancellationBlocksSend"] = false; }
                catch (OperationCanceledException) { checks["CancellationBlocksSend"] = adapter.Sends == 0; }
            }

            var models = Enumerable.Range(0, 750).Select(i => "model-" + i).ToList();
            var options = ModelTestPipeline.ModelOptions(models, "private/manual-model");
            checks["CatalogBeyond300AndManualModelKept"] = options.Contains("model-749") && options.Contains("private/manual-model") && options.Count == 751;
            checks["EmptyCatalogKeepsManualModel"] = ModelTestPipeline.ModelOptions(null, "manual").SequenceEqual(new[] { "manual" });
            checks["DuplicateModelsRemoved"] = ModelTestPipeline.ModelOptions(new[] { "a", "a", "", null, "b" }, "a").SequenceEqual(new[] { "a", "b" });

            checks["CompletionUrlNormalized"] = CustomOpenAiCompatibleAdapter.NormalizeBaseUrl("https://example.invalid/gateway/v1/chat/completions/") == "https://example.invalid/gateway/v1";
            checks["ModelUrlNormalized"] = CustomOpenAiCompatibleAdapter.NormalizeBaseUrl("https://example.invalid/api/v1/models") == "https://example.invalid/api/v1";
            checks["LocalBaseUrlPreserved"] = CustomOpenAiCompatibleAdapter.NormalizeBaseUrl("http://127.0.0.1:1234/v1/") == "http://127.0.0.1:1234/v1";
            foreach (string bad in new[] { "http://example.invalid/v1", "https://user:" + "password@example.invalid/v1", "https://example.invalid/v1?key=synthetic", "https://example.invalid/v1#fragment" })
            {
                try { CustomOpenAiCompatibleAdapter.NormalizeBaseUrl(bad); checks["InvalidEndpointRejected-" + checks.Count] = false; }
                catch (OmnixException) { checks["InvalidEndpointRejected-" + checks.Count] = true; }
            }
        }
        finally { settings.Privacy = oldPrivacy; }
        return checks;
    }
}
'@
Add-Type -TypeDefinition $source -Language CSharp -ReferencedAssemblies @($core, 'System.Core.dll')
$checks = [ProviderDiagnosticsHarness]::Run()
$failures = @($checks.GetEnumerator() | Where-Object { -not $_.Value } | ForEach-Object { $_.Key })
$report = [ordered]@{
    TestId = 'PROVIDER-DIAGNOSTICS-RUNTIME-001'
    SourceCommit = (git rev-parse HEAD).Trim()
    GeneratedUtc = [DateTime]::UtcNow.ToString('o')
    Checks = $checks
    CheckCount = $checks.Count
    FailureCount = $failures.Count
    Failures = $failures
    OverallPass = ($failures.Count -eq 0)
}
$outDir = Split-Path -Parent $OutputPath
if ($outDir) { New-Item -ItemType Directory -Force $outDir | Out-Null }
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $OutputPath -Encoding UTF8
$report | ConvertTo-Json -Depth 8
if ($failures.Count -gt 0) { exit 1 }
