using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.Errors;
using OMNIX.Core.Storage;
using OMNIX.Core.Tools;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.AiGateway
{
    public enum ConnectionDiagnosticState
    {
        Connected,
        ReachableCatalogUnavailable,
        AuthenticationFailed,
        RateLimited,
        TimedOut,
        NetworkFailed,
        ProviderRejected
    }

    public sealed class ConnectionDiagnosticResult
    {
        public ConnectionDiagnosticState State { get; set; }
        public bool EndpointReachable { get; set; }
        public bool AuthenticationProven { get; set; }
        public bool ModelCatalogAvailable { get; set; }
        public int ModelCount { get; set; }
        public ErrorCode ErrorCode { get; set; }
        public long LatencyMs { get; set; }
        public string Summary { get; set; }
    }

    public enum ModelVerificationState
    {
        Working,
        TextOnly,
        AccessDenied,
        NotFoundOrUnavailable,
        RateLimited,
        TimedOut,
        NetworkFailed,
        Incompatible,
        PrivacyBlocked,
        Failed
    }

    public sealed class ModelVerificationResult
    {
        public string ModelId { get; set; }
        public ModelVerificationState State { get; set; }
        public ErrorCode ErrorCode { get; set; }
        public long LatencyMs { get; set; }
        public string Summary { get; set; }
        public bool ToolCallingVerified { get; set; }
        public string ToolTransport { get; set; }

        public bool Working { get { return State == ModelVerificationState.Working && ToolCallingVerified; } }
    }

    /// <summary>
    /// Provider diagnostics are intentionally split into three different concepts:
    /// connection/authentication, selected-model inference, and bounded catalog verification.
    /// Synthetic diagnostics never include Office document content, chat history or screenshots.
    /// </summary>
    public static class ProviderDiagnostics
    {
        private const int MaxModelsToVerify = 100;
        private static readonly TimeSpan PerModelVerificationTimeout = TimeSpan.FromSeconds(15);

        public static async Task TestModelAsync(IProviderAdapter adapter, ProviderCredentials credentials,
            PrivacyGate privacy, CancellationToken ct)
        {
            if (adapter == null) throw new ArgumentNullException("adapter");
            if (privacy == null) throw new ArgumentNullException("privacy");
            ct.ThrowIfCancellationRequested();
            adapter.Configure(credentials);
            await privacy.EnsureAllowedAsync(adapter).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();

            await SendSyntheticAsync(adapter, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Connection test only. It never sends a chat/inference request and therefore never
        /// depends on the currently selected model. For known providers, an authenticated live
        /// model-catalog request is the strongest model-independent connection/auth test available.
        /// A 404 is reported separately because some compatible endpoints omit /models.
        /// </summary>
        public static async Task<ConnectionDiagnosticResult> TestConnectionOnlyAsync(
            IProviderAdapter adapter,
            ProviderCredentials credentials,
            CancellationToken ct)
        {
            if (adapter == null) throw new ArgumentNullException("adapter");
            ct.ThrowIfCancellationRequested();

            var sw = Stopwatch.StartNew();
            try
            {
                var modelIndependent = CloneCredentials(credentials, "");
                adapter.Configure(modelIndependent);
                var models = await adapter.ListModelsAsync(ct).ConfigureAwait(false);
                sw.Stop();
                int count = models != null ? models.Count : 0;
                // A catalog response does not prove authentication: several
                // providers serve /models publicly or keyless, and an empty
                // catalog (wrong Base URL, no local model loaded) is not a
                // working connection. Claim only what was measured.
                if (count == 0)
                    return new ConnectionDiagnosticResult
                    {
                        State = ConnectionDiagnosticState.ReachableCatalogUnavailable,
                        EndpointReachable = true,
                        AuthenticationProven = false,
                        ModelCatalogAvailable = true,
                        ModelCount = 0,
                        ErrorCode = ErrorCode.None,
                        LatencyMs = sw.ElapsedMilliseconds,
                        Summary = "Endpoint responded but its model catalog is empty. " +
                                  "Check the Base URL/account, load a local model, or enter an exact model ID and use Test model."
                    };
                return new ConnectionDiagnosticResult
                {
                    State = ConnectionDiagnosticState.Connected,
                    EndpointReachable = true,
                    AuthenticationProven = false,
                    ModelCatalogAvailable = true,
                    ModelCount = count,
                    ErrorCode = ErrorCode.None,
                    LatencyMs = sw.ElapsedMilliseconds,
                    Summary = "Connection OK. Model catalog returned " +
                              count + " model" + (count == 1 ? "" : "s") +
                              ". Authentication and inference are proven only by Test model."
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (OmnixException ex)
            {
                sw.Stop();
                string technical = ex.TechnicalDetails ?? "";
                bool httpReached = technical.IndexOf("HTTP=", StringComparison.OrdinalIgnoreCase) >= 0;

                if (ex.Code == ErrorCode.AUTH_ERROR)
                    return Result(ConnectionDiagnosticState.AuthenticationFailed, httpReached, false, false,
                        ex.Code, sw.ElapsedMilliseconds,
                        "Endpoint reached, but authentication/API-key access was rejected. No model was tested.");

                if (ex.Code == ErrorCode.MODEL_ERROR &&
                    technical.IndexOf("HTTP=404", StringComparison.OrdinalIgnoreCase) >= 0)
                    return Result(ConnectionDiagnosticState.ReachableCatalogUnavailable, true, false, false,
                        ex.Code, sw.ElapsedMilliseconds,
                        "Endpoint is reachable, but the configured Base URL does not expose a compatible /models catalog. Authentication/model access is not proven. You can still enter an exact model ID and use Test model.");

                if (ex.Code == ErrorCode.TIMEOUT)
                    return Result(ConnectionDiagnosticState.TimedOut, httpReached, false, false,
                        ex.Code, sw.ElapsedMilliseconds, "Connection test timed out before a model-independent catalog response was completed.");

                if (ex.Code == ErrorCode.NETWORK_ERROR)
                    return Result(ConnectionDiagnosticState.NetworkFailed, false, false, false,
                        ex.Code, sw.ElapsedMilliseconds, "Could not reach the provider endpoint. Check Base URL, DNS/TLS, proxy/firewall and network access.");

                if (ex.Code == ErrorCode.PROVIDER_ERROR &&
                    technical.IndexOf("rate_limit_or_quota", StringComparison.OrdinalIgnoreCase) >= 0)
                    return Result(ConnectionDiagnosticState.RateLimited, true, false, false,
                        ex.Code, sw.ElapsedMilliseconds, "Provider endpoint responded but rate/quota limits prevented the catalog check. No model was tested.");

                return Result(ConnectionDiagnosticState.ProviderRejected, httpReached, false, false,
                    ex.Code, sw.ElapsedMilliseconds, "Provider endpoint rejected the model-independent connection check. No model was tested.");
            }
        }

        // Explicit Test model click authorizes ONLY this fixed, document-free request.
        // Never reuse this path for chat, history, screenshots, or Office context.
        public static async Task TestSyntheticModelAsync(IProviderAdapter adapter, ProviderCredentials credentials, CancellationToken ct)
        {
            if (adapter == null) throw new ArgumentNullException("adapter");
            ct.ThrowIfCancellationRequested();
            adapter.Configure(credentials);
            if (adapter.Info.Kind == ProviderKind.Cloud && Settings.SettingsManager.Instance.Settings.Privacy == Settings.PrivacyMode.LocalOnly)
                throw OmnixException.PrivacyBlocked("Local Only is enabled. Select a local provider or change Privacy.");
            await SendSyntheticAsync(adapter, ct).ConfigureAwait(false);
        }

        public static async Task<ModelVerificationResult> TestSelectedModelAsync(
            string providerId,
            ProviderCredentials credentials,
            CancellationToken ct)
        {
            var result = await TestSelectedModelCoreAsync(providerId, credentials, ct).ConfigureAwait(false);
            ModelCapabilityEvidence.Record(providerId, credentials, result);
            return result;
        }

        private static async Task<ModelVerificationResult> TestSelectedModelCoreAsync(
            string providerId, ProviderCredentials credentials, CancellationToken ct)
        {
            string model = credentials != null ? credentials.Model : null;
            if (string.IsNullOrWhiteSpace(model))
                throw OmnixException.Model("Select or enter an exact model ID before using Test model.");

            var registry = new ProviderRegistry();
            var adapter = registry.Get(providerId);
            if (adapter == null) throw OmnixException.Provider("Unknown provider: " + providerId);

            adapter.Configure(CloneCredentials(credentials, model));
            if (adapter.Info.Kind == ProviderKind.Cloud &&
                Settings.SettingsManager.Instance.Settings.Privacy == Settings.PrivacyMode.LocalOnly)
                throw OmnixException.PrivacyBlocked("Local Only is enabled. Select a local provider or change Privacy.");

            var sw = Stopwatch.StartNew();
            try
            {
                ToolProbeResult probe = await ProbeOmnixToolCallingAsync(adapter, ct).ConfigureAwait(false);
                sw.Stop();

                if (probe.Verified)
                {
                    return new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.Working,
                        ErrorCode = ErrorCode.None,
                        LatencyMs = sw.ElapsedMilliseconds,
                        ToolCallingVerified = true,
                        ToolTransport = probe.Transport,
                        Summary = "Working — OMNIX tool calling verified via " + probe.Transport +
                                  " in " + sw.ElapsedMilliseconds + " ms."
                    };
                }

                if (probe.ReturnedText)
                {
                    return new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.TextOnly,
                        ErrorCode = ErrorCode.None,
                        LatencyMs = sw.ElapsedMilliseconds,
                        ToolCallingVerified = false,
                        ToolTransport = "none",
                        Summary = "Text inference works, but OMNIX tool calling was NOT verified. " +
                                  "This model may chat normally but is not verified for Excel/Word/PowerPoint actions."
                    };
                }

                return new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Incompatible,
                    ErrorCode = ErrorCode.PROVIDER_ERROR,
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

        private sealed class ToolProbeResult
        {
            public bool Verified;
            public bool ReturnedText;
            public string Transport;
        }

        private static async Task<ToolProbeResult> ProbeOmnixToolCallingAsync(
            IProviderAdapter adapter,
            CancellationToken ct)
        {
            var native = await ProbeOmnixToolCallingOnceAsync(adapter, true, ct).ConfigureAwait(false);
            if (native.Verified || !native.ReturnedText) return native;
            // One document-free fallback, within the existing caller's timeout/cancellation budget.
            var fallback = await ProbeOmnixToolCallingOnceAsync(adapter, false, ct).ConfigureAwait(false);
            return fallback.Verified ? fallback : native;
        }

        private static async Task<ToolProbeResult> ProbeOmnixToolCallingOnceAsync(
            IProviderAdapter adapter, bool useNativeTools, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var response = await adapter.SendAsync(new ChatRequest
            {
                UseNativeTools = useNativeTools,
                SystemPrompt =
                    "OMNIX PROVIDER CAPABILITY TEST. Do not use Office document data. " +
                    "Call exactly one OMNIX tool: read_office_access with an empty JSON object for args. " +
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

            ct.ThrowIfCancellationRequested();
            if (response == null)
                return new ToolProbeResult { Verified = false, ReturnedText = false, Transport = "none" };

            if (response.HasToolCalls && response.ToolCalls.Count == 1)
            {
                var native = response.ToolCalls[0];
                string name = ToolNames.Normalize(native != null ? native.Name : "");
                if (string.Equals(name, ToolNames.ReadOfficeAccess, StringComparison.Ordinal))
                {
                    JObject ignored;
                    if (TryParseObject(native != null ? native.ArgumentsJson : "{}", out ignored))
                        return new ToolProbeResult { Verified = true, ReturnedText = false, Transport = "native" };
                }
            }

            ToolCall textCall = ToolCallParser.Parse(response.Text ?? "");
            if (textCall != null &&
                string.Equals(ToolNames.Normalize(textCall.Name), ToolNames.ReadOfficeAccess, StringComparison.Ordinal))
            {
                JObject ignored;
                if (TryParseObject(textCall.ArgumentsJson, out ignored))
                    return new ToolProbeResult { Verified = true, ReturnedText = false, Transport = "text-fallback" };
            }

            return new ToolProbeResult
            {
                Verified = false,
                ReturnedText = !string.IsNullOrWhiteSpace(response.Text),
                Transport = "none"
            };
        }

        private static bool TryParseObject(string json, out JObject value)
        {
            try
            {
                value = string.IsNullOrWhiteSpace(json) ? new JObject() : OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(json);
                return true;
            }
            catch
            {
                value = null;
                return false;
            }
        }

        /// <summary>
        /// Sequential, bounded verification intentionally avoids a burst of concurrent billable
        /// requests. Each advertised model gets an isolated adapter instance and a 15-second cap.
        /// </summary>
        public static async Task<IReadOnlyList<ModelVerificationResult>> VerifyModelsAsync(
            string providerId,
            ProviderCredentials baseCredentials,
            IEnumerable<string> modelIds,
            Action<ModelVerificationResult, int, int> onResult,
            CancellationToken ct)
        {
            var models = (modelIds ?? Enumerable.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.Ordinal)
                .Take(MaxModelsToVerify)
                .ToList();

            var results = new List<ModelVerificationResult>();
            for (int i = 0; i < models.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string model = models[i];

                ModelVerificationResult result;
                using (var perModel = new CancellationTokenSource(PerModelVerificationTimeout))
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, perModel.Token))
                {
                    try
                    {
                        result = await TestSelectedModelAsync(
                            providerId,
                            CloneCredentials(baseCredentials, model),
                            linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) throw;
                        result = new ModelVerificationResult
                        {
                            ModelId = model,
                            State = ModelVerificationState.TimedOut,
                            ErrorCode = ErrorCode.TIMEOUT,
                            LatencyMs = (long)PerModelVerificationTimeout.TotalMilliseconds,
                            Summary = "Timed out."
                        };
                    }
                }

                results.Add(result);
                if (onResult != null)
                {
                    try { onResult(result, i + 1, models.Count); } catch { }
                }
            }
            return results;
        }

        private static async Task SendSyntheticAsync(IProviderAdapter adapter, CancellationToken ct)
        {
            // Model catalogs are optional on compatible servers and do not prove inference access.
            var response = await adapter.SendAsync(new ChatRequest
            {
                UserTurn = new ChatTurn
                {
                    Role = ChatRole.User,
                    Text = "Reply with OK.",
                    TimestampUtc = DateTime.UtcNow
                }
            }, null, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (response == null || response.WasCancelled || string.IsNullOrWhiteSpace(response.Text))
                throw OmnixException.Provider("The selected model returned no text. Check its model ID and text/chat support.");
        }

        public static IReadOnlyList<string> ModelOptions(IEnumerable<string> discovered, string current)
        {
            var options = (discovered ?? Enumerable.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.Ordinal).Take(5000).ToList();
            // A manually entered model need not be advertised by the server's catalog.
            if (!string.IsNullOrWhiteSpace(current) && !options.Contains(current))
                options.Insert(0, current);
            return options;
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

        private static ConnectionDiagnosticResult Result(
            ConnectionDiagnosticState state,
            bool reachable,
            bool auth,
            bool catalog,
            ErrorCode code,
            long latency,
            string summary)
        {
            return new ConnectionDiagnosticResult
            {
                State = state,
                EndpointReachable = reachable,
                AuthenticationProven = auth,
                ModelCatalogAvailable = catalog,
                ErrorCode = code,
                LatencyMs = latency,
                Summary = summary
            };
        }

        private static ModelVerificationResult ClassifyModelFailure(string model, OmnixException ex, long latency)
        {
            ModelVerificationState state;
            switch (ex.Code)
            {
                case ErrorCode.AUTH_ERROR:
                    state = ModelVerificationState.AccessDenied;
                    break;
                case ErrorCode.MODEL_ERROR:
                    state = ModelVerificationState.NotFoundOrUnavailable;
                    break;
                case ErrorCode.TIMEOUT:
                    state = ModelVerificationState.TimedOut;
                    break;
                case ErrorCode.NETWORK_ERROR:
                    state = ModelVerificationState.NetworkFailed;
                    break;
                case ErrorCode.PRIVACY_BLOCKED:
                    state = ModelVerificationState.PrivacyBlocked;
                    break;
                case ErrorCode.PROVIDER_ERROR:
                    string details = ex.TechnicalDetails ?? "";
                    if (details.IndexOf("rate_limit_or_quota", StringComparison.OrdinalIgnoreCase) >= 0)
                        state = ModelVerificationState.RateLimited;
                    else if (details.IndexOf("request_rejected", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             details.IndexOf("request_too_large", StringComparison.OrdinalIgnoreCase) >= 0)
                        state = ModelVerificationState.Incompatible;
                    else
                        state = ModelVerificationState.Failed;
                    break;
                default:
                    state = ModelVerificationState.Failed;
                    break;
            }

            string label;
            switch (state)
            {
                case ModelVerificationState.TextOnly: label = "text works; OMNIX tools not verified"; break;
                case ModelVerificationState.AccessDenied: label = "access denied"; break;
                case ModelVerificationState.NotFoundOrUnavailable: label = "model unavailable"; break;
                case ModelVerificationState.RateLimited: label = "rate/quota limited"; break;
                case ModelVerificationState.TimedOut: label = "timed out"; break;
                case ModelVerificationState.NetworkFailed: label = "network failed"; break;
                case ModelVerificationState.Incompatible: label = "not compatible with this text/chat request"; break;
                case ModelVerificationState.PrivacyBlocked: label = "blocked by Local Only privacy mode"; break;
                default: label = "failed"; break;
            }

            return new ModelVerificationResult
            {
                ModelId = model,
                State = state,
                ErrorCode = ex.Code,
                LatencyMs = latency,
                Summary = label + " — " + ex.Message
            };
        }
    }
}
