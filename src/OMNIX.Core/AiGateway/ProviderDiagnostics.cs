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
using OMNIX.Core.Ui;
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
        /// <summary>Detect bound: the Settings operation token is
        /// 25s, so Detect imposes its own 24s deadline and reports an
        /// honest TimedOut row instead of surfacing as a user cancel
        /// at 25s (the catalog client's own 60s deadline was
        /// unreachable from Detect). The Test-models connection step
        /// keeps the longer 60s catalog bound: its operation budget
        /// is minutes, and a slow-but-real catalog must not block
        /// every probe.</summary>
        internal static readonly TimeSpan DetectTimeout =
            TimeSpan.FromSeconds(24);
        internal static readonly TimeSpan TestConnectionTimeout =
            TimeSpan.FromSeconds(60);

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
            return DetectModelsCoreAsync(FreshAdapter(providerId),
                credentials, ct, DetectTimeout);
        }

        // Adapter-injected core: the public entry point always builds a
        // fresh registry adapter; acceptance harnesses reflect this core
        // with a deterministic fake so no network/key is involved.
        private static Task<ConnectionTestResult> DetectModelsCoreAsync(
            IProviderAdapter adapter, ProviderCredentials credentials,
            CancellationToken ct)
        {
            return DetectModelsCoreAsync(adapter, credentials, ct,
                DetectTimeout);
        }

        private static async Task<ConnectionTestResult> DetectModelsCoreAsync(
            IProviderAdapter adapter, ProviderCredentials credentials,
            CancellationToken ct, TimeSpan timeout)
        {
            string providerId = adapter != null && adapter.Info != null
                ? adapter.Info.Id : "unknown";
            // Defense-in-depth: a catalog echoing the key back as a
            // model id must redact in every journal/bug export.
            if (credentials != null)
                LogRedactor.RegisterKnownSecret(credentials.ApiKey);
            RuntimeDiagnosticJournal.Settings("detect_models", "start", null,
                "provider=" + providerId);
            var total = Stopwatch.StartNew();
            try
            {
                ConnectionTestResult result;
                using (var deadline = CancellationTokenSource
                    .CreateLinkedTokenSource(ct))
                {
                    if (timeout > TimeSpan.Zero)
                        deadline.CancelAfter(timeout);
                    try
                    {
                        result = await DetectModelsCoreInnerAsync(
                            adapter, credentials, deadline.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                        when (!ct.IsCancellationRequested)
                    {
                        // Our deadline, not the user's Stop: an
                        // honest TimedOut connection row.
                        result = new ConnectionTestResult
                        {
                            State = ConnectionTestState.TimedOut,
                            EndpointReachable = false,
                            CatalogAvailable = false,
                            DiscoveredModels = new List<string>(),
                            ErrorCategory =
                                ErrorCode.TIMEOUT.ToString(),
                            LatencyMs = total.ElapsedMilliseconds,
                            Summary = "Model discovery timed out after " +
                                (int)timeout.TotalSeconds +
                                "s. The endpoint may be slow; " +
                                "Test model(s) allows a longer " +
                                "catalog wait."
                        };
                    }
                }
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
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Settings("detect_models",
                    "exception", total.ElapsedMilliseconds,
                    "provider=" + providerId +
                    "; type=" + ex.GetType().Name);
                throw;
            }
        }

        private static async Task<ConnectionTestResult> DetectModelsCoreInnerAsync(
            IProviderAdapter adapter, ProviderCredentials credentials, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            if (BlankDisplayedEndpoint(adapter, credentials))
                return Connection(ConnectionTestState.ProviderRejected,
                    false, false, null, ErrorCode.MODEL_ERROR, null, sw,
                    "Enter a Base URL first; nothing was sent to the saved endpoint.");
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
                var rejected = Connection(ConnectionTestState.ProviderRejected, false, false, null,
                    ErrorCode.PROVIDER_ERROR, null, sw,
                    "Provider configuration was rejected before the catalog request (" +
                    ex.GetType().Name + "). Check the provider settings and Base URL.");
                // Probing every model would repeat this identical
                // local rejection; block the probe phase.
                rejected.ConfigurationRejected = true;
                return rejected;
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
            if (credentials != null)
                LogRedactor.RegisterKnownSecret(credentials.ApiKey);
            RuntimeDiagnosticJournal.Settings("test_models", "start", null,
                "provider=" + providerId +
                "; detected=" + (detectedModels != null
                    ? detectedModels.Count() : 0) +
                "; selected=" + Ui.SettingsInput.SafeMonitorToken(selectedModel));
            var total = Stopwatch.StartNew();
            try
            {
                var run = await ModelTestPipeline.RunAsync(
                detectedModels,
                selectedModel,
                token => DetectModelsCoreAsync(FreshAdapter(providerId),
                    credentials, token, TestConnectionTimeout),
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
                // Fresh 401: key is dead for every model; purge
                // cached capability evidence so the next run /
                // gateway does not re-serve stale Working rows.
                if (run.Results != null && run.Results.Any(r => r != null &&
                        !r.FromCache &&
                        r.State == ModelVerificationState.AccessDenied &&
                        ((r.HttpStatus.HasValue &&
                          r.HttpStatus.Value == 401) ||
                         (!r.HttpStatus.HasValue &&
                          r.ErrorCategory == "AUTH_ERROR"))))
                    foreach (var row in run.Results)
                        if (row != null)
                            ModelCapabilityEvidence.Forget(providerId,
                                CloneCredentials(credentials, row.ModelId));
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
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Settings("test_models",
                    "exception", total.ElapsedMilliseconds,
                    "provider=" + providerId +
                    "; type=" + ex.GetType().Name);
                throw;
            }
        }

        private static IProviderAdapter FreshAdapter(string providerId)
        {
            var adapter = new ProviderRegistry().Get(providerId);
            if (adapter == null) throw OmnixException.Provider("Unknown provider: " + providerId);
            return adapter;
        }

        // Transient Detect/Test credentials come from the DISPLAYED
        // fields only: a blank custom Base URL must not fall back
        // (in adapter Configure) to the saved endpoint and send the
        // newly typed key to the endpoint the user just cleared.
        private static bool BlankDisplayedEndpoint(
            IProviderAdapter adapter, ProviderCredentials credentials)
        {
            string id = adapter != null && adapter.Info != null
                ? adapter.Info.Id : null;
            return (id == "custom" || id == "agentrouter") &&
                (credentials == null ||
                 string.IsNullOrWhiteSpace(credentials.BaseUrl));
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
                "provider=" + providerId + "; model=" + Ui.SettingsInput.SafeMonitorToken(model));
            var total = Stopwatch.StartNew();
            try
            {
                var result = await ProbeModelCoreInnerAsync(
                    adapter, credentials, model, ct).ConfigureAwait(false);
                RuntimeDiagnosticJournal.Settings("model_probe",
                    result.State.ToString(), total.ElapsedMilliseconds,
                    "provider=" + providerId + "; model=" + Ui.SettingsInput.SafeMonitorToken(model) +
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
                    "provider=" + providerId + "; model=" + Ui.SettingsInput.SafeMonitorToken(model));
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
                if (BlankDisplayedEndpoint(adapter, credentials))
                    throw OmnixException.Model(
                        "Enter a Base URL first; nothing was sent to the saved endpoint.");
                adapter.Configure(CloneCredentials(credentials, model));
                if (PrivacyBlocks(adapter))
                    throw OmnixException.PrivacyBlocked(
                        "Local Only is enabled; nothing was sent. " +
                        "The selected provider stays selected — " +
                        "check Privacy Mode in Settings.");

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

                // Gateway model substitution: the response names a
                // DIFFERENT served model than the one probed (router
                // silently fell back). Marking the requested model
                // Working recorded evidence for a model that never
                // answered. Flag it and verify nothing.
                if (response != null &&
                    IsModelSubstitution(model, response.Model))
                    return new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.Incompatible,
                        ErrorCategory = ErrorCode.PROVIDER_ERROR.ToString(),
                        LatencyMs = sw.ElapsedMilliseconds,
                        ToolCallingVerified = false,
                        ToolTransport = "none",
                        Summary = "Gateway served a different model (" +
                            SettingsInput.SafeMonitorToken(response.Model) +
                            ") than the one tested (" +
                            SettingsInput.SafeMonitorToken(model) +
                            "); substitution flagged, tool calling NOT " +
                            "verified for the requested model."
                    };

                string actualModel = response == null ? null
                    : response.Model;
                string actualNote = string.IsNullOrWhiteSpace(actualModel)
                    ? "" : " Served model: " +
                        SettingsInput.SafeMonitorToken(actualModel) + ".";
                // Probe finish gating (net0937): length/filter/
                // error/unknown finish beside a tool call is not
                // proof the model works.
                string transport = response != null &&
                    Http.ProviderProtocol.IsProbeSuccessFinish(response.FinishReason)
                    ? VerifiedTransport(response) : null;
                if (transport != null)
                    return new ModelVerificationResult
                    {
                        ModelId = model,
                        ActualModelId = actualModel,
                        State = ModelVerificationState.Working,
                        ErrorCategory = ErrorCode.None.ToString(),
                        LatencyMs = sw.ElapsedMilliseconds,
                        ToolCallingVerified = true,
                        ToolTransport = transport,
                        Summary = "Working — OMNIX tool calling verified via " + transport +
                                  " in " + sw.ElapsedMilliseconds + " ms." +
                                  actualNote
                    };

                if (response != null && !string.IsNullOrWhiteSpace(response.Text) &&
                    Http.ProviderProtocol.IsProbeSuccessFinish(response.FinishReason))
                    return new ModelVerificationResult
                    {
                        ModelId = model,
                        ActualModelId = actualModel,
                        State = ModelVerificationState.TextOnly,
                        ErrorCategory = ErrorCode.None.ToString(),
                        LatencyMs = sw.ElapsedMilliseconds,
                        ToolCallingVerified = false,
                        ToolTransport = "none",
                        Summary = "Text inference works, but OMNIX tool calling was NOT verified. " +
                                  "This model may chat normally but is not verified for Excel/Word/PowerPoint actions." +
                                  actualNote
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
            catch (Exception ex)
            {
                // Generic adapter/config crash: Detect already maps
                // this to a row, but the probe let it escape and the
                // pipeline collapsed it to a bare "failed
                // unexpectedly" with no type evidence. Type only —
                // the message can echo endpoint/key material.
                sw.Stop();
                return new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Failed,
                    ErrorCategory = "CORE_ERROR",
                    LatencyMs = sw.ElapsedMilliseconds,
                    ToolCallingVerified = false,
                    ToolTransport = "none",
                    Summary = "failed — provider probe crashed (" +
                        ex.GetType().Name +
                        "). Check the provider settings and Base URL."
                };
            }
        }

        /// <summary>True when the served model id plainly is not the
        /// requested one. Tolerant of canonical forms providers
        /// legitimately return: dated/versioned suffixes
        /// (gpt-4o -&gt; gpt-4o-2024-08-06), provider prefixes
        /// (openai/gpt-4o) and case. An absent served id proves
        /// nothing either way and is not a substitution.</summary>
        public static bool IsModelSubstitution(string requested,
            string served)
        {
            if (string.IsNullOrWhiteSpace(requested) ||
                string.IsNullOrWhiteSpace(served)) return false;
            string req = requested.Trim().ToLowerInvariant();
            string got = served.Trim().ToLowerInvariant();
            if (req == got) return false;
            string reqBase = req.Substring(req.LastIndexOf('/') + 1);
            string gotBase = got.Substring(got.LastIndexOf('/') + 1);
            if (reqBase == gotBase) return false;
            // Versioned canonical id extends the requested alias.
            if (gotBase.StartsWith(reqBase + "-", StringComparison.Ordinal) ||
                gotBase.StartsWith(reqBase + "_", StringComparison.Ordinal) ||
                gotBase.StartsWith(reqBase + ":", StringComparison.Ordinal) ||
                reqBase.StartsWith(gotBase + "-", StringComparison.Ordinal) ||
                reqBase.StartsWith(gotBase + "_", StringComparison.Ordinal) ||
                reqBase.StartsWith(gotBase + ":", StringComparison.Ordinal))
                return false;
            return true;
        }

        private static string VerifiedTransport(ChatResponse response)
        {
            if (response == null) return null;
            // A truncated/filtered/errored turn proves nothing: a
            // tool block salvaged from a length-cut reply previously
            // marked the model Working.
            string finish = response.FinishReason;
            if (finish == Http.ProviderProtocol.FinishLength ||
                finish == Http.ProviderProtocol.FinishContentFilter ||
                finish == Http.ProviderProtocol.FinishError ||
                finish == Http.ProviderProtocol.FinishPauseTurn)
                return null;
            if (response.HasToolCalls)
            {
                // Any valid read_office_access call verifies native tool
                // calling; a model that emits it twice (or beside a
                // second call) was previously misclassified TextOnly /
                // Incompatible even though tool calling plainly works.
                // read_office_access takes NO arguments: a call with
                // invented arguments is not the verified shape.
                foreach (var native in response.ToolCalls)
                {
                    if (!string.Equals(ToolNames.Normalize(native != null ? native.Name : ""),
                            ToolNames.ReadOfficeAccess, StringComparison.Ordinal))
                        continue;
                    JObject args;
                    if (TryParseObject(native != null ? native.ArgumentsJson : "{}", out args) &&
                        args.Count == 0)
                        return "native";
                }
            }
            ToolCall textCall = ToolCallParser.Parse(response.Text ?? "");
            if (textCall != null &&
                string.Equals(ToolNames.Normalize(textCall.Name),
                    ToolNames.ReadOfficeAccess, StringComparison.Ordinal))
            {
                JObject args;
                if (TryParseObject(textCall.ArgumentsJson, out args) &&
                    args.Count == 0)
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
            if (http == 402 || Http.ProviderProtocol.ProviderCategory(technical) == "payment_required")
                return Connection(ConnectionTestState.PaymentRequired, reached, false, null,
                    ex.Code, http, sw,
                    "Provider needs payment/credit (402). Top up the account, then test again.");
            if (http == 429 || Http.ProviderProtocol.ProviderCategory(technical) == "rate_limit_or_quota")
                return Connection(ConnectionTestState.RateLimited, reached, false, null,
                    ex.Code, http, sw,
                    "Rate/quota limit reached (429). Wait a little, then test again.");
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
            else if (Http.ProviderProtocol.ProviderCategory(technical) == "payment_required")
                state = ModelVerificationState.PaymentRequired;
            else if (Http.ProviderProtocol.ProviderCategory(technical) == "rate_limit_or_quota")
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
                        {
                            string category = Http.ProviderProtocol.ProviderCategory(technical);
                            state = category == "request_rejected" ||
                                    category == "request_too_large" ||
                                    category == "native_tools_unsupported"
                                ? ModelVerificationState.Incompatible
                                : ModelVerificationState.Failed;
                        }
                        break;
                    default: state = ModelVerificationState.Failed; break;
                }
            }

            string label;
            switch (state)
            {
                case ModelVerificationState.AccessDenied: label = "access denied — check the API key"; break;
                case ModelVerificationState.PaymentRequired: label = "payment/credit required — top up the account"; break;
                case ModelVerificationState.NotFoundOrUnavailable: label = "model unavailable"; break;
                case ModelVerificationState.RateLimited: label = "rate/quota limited — wait a little"; break;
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
            // Exact field only: substring matching let a nested
            // "note=HTTP=401" or "HTTP=401x" classify a connection
            // test as auth-failed (same lookalike class as the
            // retry gate). Conflicting duplicates fail closed.
            string field = Http.ProviderProtocol.DetailFieldValue(
                technical, "HTTP");
            int value;
            return field != null && int.TryParse(field, out value) &&
                   value >= 100 && value <= 599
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
