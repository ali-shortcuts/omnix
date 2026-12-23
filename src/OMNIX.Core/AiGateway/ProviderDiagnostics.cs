using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;
using OMNIX.Core.Storage;
using OMNIX.Core.Tools;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Provider side of the single Settings model flow, identical for
    /// preset and Custom (OpenAI/Anthropic/Gemini-compatible) providers:
    /// Detect models = one catalog request; Test model(s) = that same
    /// connection/catalog request followed by exactly one minimal,
    /// document-free tool-calling probe per detected/selected model
    /// (ModelTestPipeline bounds concurrency, timeout and Stop).
    /// There are no separate connection/verify actions any more.
    /// Synthetic probes never include Office document content, chat
    /// history or screenshots, and provider response bodies are never
    /// copied into results (HttpStatusMapper redacts them upstream).
    /// </summary>
    public static class ProviderDiagnostics
    {
        /// <summary>
        /// Detect models: one model-catalog request. A catalog response
        /// does not prove authentication (several providers serve /models
        /// publicly or keyless), so this only reports reachability and
        /// the listed models; working/not-working is proven per model by
        /// Test model(s). Endpoints without a catalog (404/405/501 or an
        /// empty list, common for custom servers) report
        /// CatalogUnavailable so the UI offers honest manual entry.
        /// </summary>
        public static Task<ConnectionTestResult> DetectModelsAsync(
            string providerId, ProviderCredentials credentials, CancellationToken ct)
        {
            return DetectModelsCoreAsync(FreshAdapter(providerId), credentials, ct);
        }

        // Adapter-injected core: the public entry point always builds a
        // fresh registry adapter; acceptance harnesses reflect this core
        // with a deterministic fake so no network/key is involved.
        private static async Task<ConnectionTestResult> DetectModelsCoreAsync(
            IProviderAdapter adapter, ProviderCredentials credentials, CancellationToken ct)
        {
            string providerId = adapter != null && adapter.Info != null
                ? adapter.Info.Id : "unknown";
            RuntimeDiagnosticJournal.Settings("detect_models", "start", null,
                "provider=" + providerId);
            var total = Stopwatch.StartNew();
            try
            {
                var result = await DetectModelsCoreInnerAsync(adapter, credentials, ct)
                    .ConfigureAwait(false);
                RuntimeDiagnosticJournal.Settings("detect_models",
                    result.State.ToString(), total.ElapsedMilliseconds,
                    "provider=" + providerId +
                    "; models=" + result.ModelCount +
                    "; reachable=" + result.EndpointReachable +
                    "; catalog=" + result.CatalogAvailable +
                    (result.HttpStatus.HasValue
                        ? "; http=" + result.HttpStatus.Value : "") +
                    "; error=" + (result.ErrorCategory ?? "None"));
                return result;
            }
            catch (OperationCanceledException)
            {
                RuntimeDiagnosticJournal.Settings("detect_models", "cancelled",
                    total.ElapsedMilliseconds, "provider=" + providerId);
                throw;
            }
        }

        private static async Task<ConnectionTestResult> DetectModelsCoreInnerAsync(
            IProviderAdapter adapter, ProviderCredentials credentials, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            try
            {
                adapter.Configure(CloneCredentials(credentials, ""));
                if (PrivacyBlocks(adapter))
                    return Connection(ConnectionTestState.PrivacyBlocked, false, false, null,
                        ErrorCode.PRIVACY_BLOCKED, null, sw,
                        "Local Only privacy mode blocks this cloud provider.");
                var models = await adapter.ListModelsAsync(ct).ConfigureAwait(false);
                sw.Stop();
                var listed = (models ?? new List<string>())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x.Trim())
                    .Distinct(StringComparer.Ordinal).ToList();
                if (listed.Count == 0)
                    return Connection(ConnectionTestState.CatalogUnavailable, true, true, listed,
                        ErrorCode.None, null, sw,
                        "Endpoint responded but lists no models. Enter an exact model ID manually; it can still be tested and selected.");
                return Connection(ConnectionTestState.Connected, true, true, listed,
                    ErrorCode.None, null, sw,
                    "Connection OK. " + listed.Count + " model" +
                    (listed.Count == 1 ? "" : "s") + " listed.");
            }
            catch (OperationCanceledException) { throw; }
            catch (OmnixException ex)
            {
                sw.Stop();
                return ClassifyConnectionFailure(ex, sw);
            }
            catch (Exception ex)
            {
                sw.Stop();
                // Configure can reject a custom endpoint (bad Base URL)
                // before any request; surface that as a provider
                // rejection, not a crash. The raw exception message is
                // never copied into the summary: transport/config
                // exceptions can echo the endpoint URL or key material.
                // (Local validation failures arrive as OmnixException
                // above with their safe localized message.)
                return Connection(ConnectionTestState.ProviderRejected, false, false, null,
                    ErrorCode.PROVIDER_ERROR, null, sw,
                    "Provider configuration was rejected before the catalog request (" +
                    ex.GetType().Name + "). Check the provider settings and Base URL.");
            }
        }

        /// <summary>
        /// Test model(s): connection/catalog first, then one probe for
        /// every detected model plus the selected/manual model. The
        /// selected model is inside that set exactly once and is never
        /// auto-switched; the user picks a Working model afterwards.
        /// Each probe gets an isolated adapter instance because adapters
        /// mutate state on Configure and probes run concurrently.
        /// </summary>
        public static async Task<ModelTestRunResult> TestModelsAsync(
            string providerId,
            ProviderCredentials credentials,
            IEnumerable<string> detectedModels,
            string selectedModel,
            Action<IReadOnlyList<string>, ConnectionTestResult> onCandidates,
            Action<ModelVerificationResult, int, int> onResult,
            CancellationToken ct)
        {
            RuntimeDiagnosticJournal.Settings("test_models", "start", null,
                "provider=" + providerId +
                "; detected=" + (detectedModels != null
                    ? detectedModels.Count() : 0) +
                "; selected=" + (selectedModel ?? ""));
            var total = Stopwatch.StartNew();
            try
            {
                var run = await ModelTestPipeline.RunAsync(
                detectedModels,
                selectedModel,
                token => DetectModelsAsync(providerId, credentials, token),
                async (model, token) =>
                {
                    var result = await ProbeModelAsync(providerId, credentials, model, token)
                        .ConfigureAwait(false);
                    // A probe abandoned by the per-model timeout/Stop may
                    // still finish late; its verdict must not overwrite
                    // the TimedOut/Cancelled row the user already saw.
                    if (!token.IsCancellationRequested)
                        ModelCapabilityEvidence.Record(
                            providerId, CloneCredentials(credentials, model), result);
                    return result;
                },
                onCandidates,
                onResult,
                ModelTestPipeline.DefaultMaxConcurrency,
                ModelTestPipeline.DefaultPerModelTimeout,
                ct,
                model => ModelCapabilityEvidence.TryGetFreshProbeResult(
                    providerId, CloneCredentials(credentials, model),
                    TimeSpan.FromMinutes(10))).ConfigureAwait(false);
                int working = run.Results != null
                    ? run.Results.Count(x => x.Working) : 0;
                int textOnly = run.Results != null
                    ? run.Results.Count(x =>
                        x.State == ModelVerificationState.TextOnly) : 0;
                RuntimeDiagnosticJournal.Settings("test_models",
                    run.Cancelled ? "cancelled" : "complete",
                    total.ElapsedMilliseconds,
                    "provider=" + providerId +
                    "; connection=" + (run.Connection != null
                        ? run.Connection.State.ToString() : "unknown") +
                    "; detected=" + run.DetectedCount +
                    "; tested=" + (run.Results != null ? run.Results.Count : 0) +
                    "; working=" + working +
                    "; textOnly=" + textOnly +
                    "; cached=" + run.CachedCount +
                    "; truncated=" + run.Truncated);
                return run;
            }
            catch (OperationCanceledException)
            {
                RuntimeDiagnosticJournal.Settings("test_models", "cancelled",
                    total.ElapsedMilliseconds, "provider=" + providerId);
                throw;
            }
        }

        private static IProviderAdapter FreshAdapter(string providerId)
        {
            var adapter = new ProviderRegistry().Get(providerId);
            if (adapter == null) throw OmnixException.Provider("Unknown provider: " + providerId);
            return adapter;
        }

        private static bool PrivacyBlocks(IProviderAdapter adapter)
        {
            return adapter.Info.Kind == ProviderKind.Cloud &&
                Settings.SettingsManager.Instance.Settings.Privacy == Settings.PrivacyMode.LocalOnly;
        }

        /// <summary>
        /// Exactly one small request: native tools declared and the
        /// text-protocol fallback described in the same prompt, so a
        /// model that answers either way is verified without a second,
        /// duplicate paid call.
        /// </summary>
        private static Task<ModelVerificationResult> ProbeModelAsync(
            string providerId, ProviderCredentials credentials, string model, CancellationToken ct)
        {
            // Fresh adapter per model: probes run concurrently and
            // adapters mutate state on Configure.
            return ProbeModelCoreAsync(
                FreshAdapter(providerId), credentials, model, ct);
        }

        // Adapter-injected core (see DetectModelsCoreAsync).
        private static async Task<ModelVerificationResult> ProbeModelCoreAsync(
            IProviderAdapter adapter, ProviderCredentials credentials, string model, CancellationToken ct)
        {
            string providerId = adapter != null && adapter.Info != null
                ? adapter.Info.Id : "unknown";
            RuntimeDiagnosticJournal.Settings("model_probe", "start", null,
                "provider=" + providerId + "; model=" + model);
            var total = Stopwatch.StartNew();
            try
            {
                var result = await ProbeModelCoreInnerAsync(
                    adapter, credentials, model, ct).ConfigureAwait(false);
                RuntimeDiagnosticJournal.Settings("model_probe",
                    result.State.ToString(), total.ElapsedMilliseconds,
                    "provider=" + providerId + "; model=" + model +
                    "; transport=" + (result.ToolTransport ?? "none") +
                    "; error=" + (result.ErrorCategory ?? "None") +
                    (result.HttpStatus.HasValue
                        ? "; http=" + result.HttpStatus.Value : ""));
                return result;
            }
            catch (OperationCanceledException)
            {
                RuntimeDiagnosticJournal.Settings("model_probe", "cancelled",
                    total.ElapsedMilliseconds,
                    "provider=" + providerId + "; model=" + model);
                throw;
            }
        }

        private static async Task<ModelVerificationResult> ProbeModelCoreInnerAsync(
            IProviderAdapter adapter, ProviderCredentials credentials, string model, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                ct.ThrowIfCancellationRequested();
                adapter.Configure(CloneCredentials(credentials, model));
                if (PrivacyBlocks(adapter))
                    throw OmnixException.PrivacyBlocked(
                        "Local Only is enabled. Select a local provider or change Privacy.");

                var response = await adapter.SendAsync(new ChatRequest
                {
                    UseNativeTools = true,
                    // Speed lane: one-tool schema + small output cap.
                    // Shipping all 31 schemas (~19k chars) and an
                    // unbounded completion per model made slow/free
                    // endpoints time out before answering the probe.
                    NativeToolNames = new List<string> { ToolNames.ReadOfficeAccess },
                    // 1024, not smaller: reasoning models spend
                    // output tokens thinking before the tool call;
                    // a tighter cap misclassifies them TextOnly.
                    MaxOutputTokens = 1024,
                    SystemPrompt =
                        "OMNIX PROVIDER CAPABILITY TEST. Do not use Office document data. " +
                        "Call exactly one OMNIX tool: read_office_access (it takes no arguments). " +
                        "If native function/tool calling is unavailable, return exactly one OMNIX text-protocol tool block: " +
                        "<tool_call>omnix_tool {\"tool\":\"read_office_access\",\"args\":{}}</tool_call>. " +
                        "Do not answer with prose.",
                    UserTurn = new ChatTurn
                    {
                        Role = ChatRole.User,
                        Text = "Run the safe OMNIX read_office_access capability probe now.",
                        TimestampUtc = DateTime.UtcNow
                    }
                }, null, ct).ConfigureAwait(false);
                sw.Stop();
                ct.ThrowIfCancellationRequested();

                string transport = VerifiedTransport(response);
                if (transport != null)
                    return new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.Working,
                        ErrorCategory = ErrorCode.None.ToString(),
                        LatencyMs = sw.ElapsedMilliseconds,
                        ToolCallingVerified = true,
                        ToolTransport = transport,
                        Summary = "Working — OMNIX tool calling verified via " + transport +
                                  " in " + sw.ElapsedMilliseconds + " ms."
                    };

                if (response != null && !string.IsNullOrWhiteSpace(response.Text))
                    return new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.TextOnly,
                        ErrorCategory = ErrorCode.None.ToString(),
                        LatencyMs = sw.ElapsedMilliseconds,
                        ToolCallingVerified = false,
                        ToolTransport = "none",
                        Summary = "Text inference works, but OMNIX tool calling was NOT verified. " +
                                  "This model may chat normally but is not verified for Excel/Word/PowerPoint actions."
                    };

                return new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Incompatible,
                    ErrorCategory = ErrorCode.PROVIDER_ERROR.ToString(),
                    LatencyMs = sw.ElapsedMilliseconds,
                    ToolCallingVerified = false,
                    ToolTransport = "none",
                    Summary = "The model returned neither a valid OMNIX tool call nor useful text."
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (OmnixException ex)
            {
                sw.Stop();
                return ClassifyModelFailure(model, ex, sw.ElapsedMilliseconds);
            }
        }

        private static string VerifiedTransport(ChatResponse response)
        {
            if (response == null) return null;
            if (response.HasToolCalls)
            {
                // Any valid read_office_access call verifies native tool
                // calling; a model that emits it twice (or beside a
                // second call) was previously misclassified TextOnly /
                // Incompatible even though tool calling plainly works.
                foreach (var native in response.ToolCalls)
                {
                    if (!string.Equals(ToolNames.Normalize(native != null ? native.Name : ""),
                            ToolNames.ReadOfficeAccess, StringComparison.Ordinal))
                        continue;
                    JObject ignored;
                    if (TryParseObject(native != null ? native.ArgumentsJson : "{}", out ignored))
                        return "native";
                }
            }
            ToolCall textCall = ToolCallParser.Parse(response.Text ?? "");
            if (textCall != null &&
                string.Equals(ToolNames.Normalize(textCall.Name),
                    ToolNames.ReadOfficeAccess, StringComparison.Ordinal))
            {
                JObject ignored;
                if (TryParseObject(textCall.ArgumentsJson, out ignored))
                    return "text-fallback";
            }
            return null;
        }

        private static bool TryParseObject(string json, out JObject value)
        {
            try
            {
                value = string.IsNullOrWhiteSpace(json)
                    ? new JObject()
                    : Http.ProviderProtocol.ParseObjectBounded(json);
                return true;
            }
            catch
            {
                value = null;
                return false;
            }
        }

        private static ConnectionTestResult ClassifyConnectionFailure(OmnixException ex, Stopwatch sw)
        {
            string technical = ex.TechnicalDetails ?? "";
            int? http = HttpStatusOf(technical);
            bool reached = http.HasValue;

            if (ex.Code == ErrorCode.AUTH_ERROR || http == 401 || http == 403)
                return Connection(ConnectionTestState.AuthenticationFailed, reached, false, null,
                    ex.Code, http, sw,
                    "Endpoint reached, but the API key/access was rejected (401/403). Fix the key, then test again.");
            if (http == 402 || technical.IndexOf("payment_required", StringComparison.OrdinalIgnoreCase) >= 0)
                return Connection(ConnectionTestState.PaymentRequired, reached, false, null,
                    ex.Code, http, sw,
                    "Provider needs payment/credit (402). Top up, or pick a free provider/model.");
            if (http == 429 || technical.IndexOf("rate_limit_or_quota", StringComparison.OrdinalIgnoreCase) >= 0)
                return Connection(ConnectionTestState.RateLimited, reached, false, null,
                    ex.Code, http, sw,
                    "Rate/quota limit reached (429). Wait a little, or switch provider/model.");
            if (http.HasValue && ModelTestPipeline.IsListingUnsupportedStatus(http.Value))
                return Connection(ConnectionTestState.CatalogUnavailable, true, false, null,
                    ex.Code, http, sw,
                    "This endpoint does not list models. Enter an exact model ID manually; it can still be tested and selected.");
            if (ex.Code == ErrorCode.TIMEOUT)
                return Connection(ConnectionTestState.TimedOut, reached, false, null,
                    ex.Code, http, sw, "Connection timed out.");
            if (ex.Code == ErrorCode.NETWORK_ERROR)
                return Connection(ConnectionTestState.NetworkFailed, false, false, null,
                    ex.Code, http, sw,
                    "Could not reach the provider endpoint. Check Base URL, DNS/TLS, proxy/firewall and network access.");
            if (ex.Code == ErrorCode.PRIVACY_BLOCKED)
                return Connection(ConnectionTestState.PrivacyBlocked, reached, false, null,
                    ex.Code, http, sw, ex.Message);
            return Connection(ConnectionTestState.ProviderRejected, reached, false, null,
                ex.Code, http, sw,
                "Provider endpoint rejected the connection/catalog request" +
                (http.HasValue ? " (HTTP " + http.Value + ")" : "") + " — " + ex.Message);
        }

        private static ModelVerificationResult ClassifyModelFailure(
            string model, OmnixException ex, long latency)
        {
            string technical = ex.TechnicalDetails ?? "";
            int? http = HttpStatusOf(technical);
            ModelVerificationState state;
            if (http.HasValue && http.Value != 404)
                state = ModelTestPipeline.StateForHttpStatus(http.Value);
            else if (technical.IndexOf("payment_required", StringComparison.OrdinalIgnoreCase) >= 0)
                state = ModelVerificationState.PaymentRequired;
            else if (technical.IndexOf("rate_limit_or_quota", StringComparison.OrdinalIgnoreCase) >= 0)
                state = ModelVerificationState.RateLimited;
            else
            {
                switch (ex.Code)
                {
                    case ErrorCode.AUTH_ERROR: state = ModelVerificationState.AccessDenied; break;
                    case ErrorCode.MODEL_ERROR: state = ModelVerificationState.NotFoundOrUnavailable; break;
                    case ErrorCode.TIMEOUT: state = ModelVerificationState.TimedOut; break;
                    case ErrorCode.NETWORK_ERROR: state = ModelVerificationState.NetworkFailed; break;
                    case ErrorCode.PRIVACY_BLOCKED: state = ModelVerificationState.PrivacyBlocked; break;
                    case ErrorCode.PROVIDER_ERROR:
                        state = technical.IndexOf("request_rejected", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                technical.IndexOf("request_too_large", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                technical.IndexOf("native_tools_unsupported", StringComparison.OrdinalIgnoreCase) >= 0
                            ? ModelVerificationState.Incompatible
                            : ModelVerificationState.Failed;
                        break;
                    default: state = ModelVerificationState.Failed; break;
                }
            }

            string label;
            switch (state)
            {
                case ModelVerificationState.AccessDenied: label = "access denied — check the API key"; break;
                case ModelVerificationState.PaymentRequired: label = "payment/credit required — top up or pick a free model"; break;
                case ModelVerificationState.NotFoundOrUnavailable: label = "model unavailable"; break;
                case ModelVerificationState.RateLimited: label = "rate/quota limited — wait or switch model"; break;
                case ModelVerificationState.TimedOut: label = "timed out"; break;
                case ModelVerificationState.NetworkFailed: label = "network failed"; break;
                case ModelVerificationState.Incompatible: label = "not compatible with this request"; break;
                case ModelVerificationState.PrivacyBlocked: label = "blocked by Local Only privacy mode"; break;
                default: label = "failed"; break;
            }

            return new ModelVerificationResult
            {
                ModelId = model,
                State = state,
                ErrorCategory = ex.Code.ToString(),
                HttpStatus = http,
                LatencyMs = latency,
                Summary = label + (http.HasValue ? " (HTTP " + http.Value + ")" : "") +
                          " — " + ex.Message
            };
        }

        private static int? HttpStatusOf(string technical)
        {
            if (string.IsNullOrEmpty(technical)) return null;
            int at = technical.IndexOf("HTTP=", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            int start = at + 5, end = start;
            while (end < technical.Length && char.IsDigit(technical[end])) end++;
            int value;
            return end > start && int.TryParse(technical.Substring(start, end - start), out value)
                ? (int?)value : null;
        }

        private static ConnectionTestResult Connection(
            ConnectionTestState state, bool reachable, bool catalog,
            IReadOnlyList<string> models, ErrorCode code, int? http,
            Stopwatch sw, string summary)
        {
            return new ConnectionTestResult
            {
                State = state,
                EndpointReachable = reachable,
                CatalogAvailable = catalog,
                DiscoveredModels = models ?? new List<string>(),
                ErrorCategory = code.ToString(),
                HttpStatus = http,
                LatencyMs = sw.ElapsedMilliseconds,
                Summary = summary
            };
        }

        private static ProviderCredentials CloneCredentials(ProviderCredentials source, string model)
        {
            return new ProviderCredentials
            {
                ApiKey = source != null ? source.ApiKey : null,
                BaseUrl = source != null ? source.BaseUrl : null,
                ApiType = source != null ? source.ApiType : null,
                Model = model ?? ""
            };
        }
    }
}
