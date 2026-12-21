using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Per-model status shown under Settings &gt; Models. Unknown is the
    /// honest pre-test state after Detect models; it is not a failure.
    /// Working means the one document-free probe verified OMNIX tool
    /// calling; TextOnly means inference answered but tools did not.
    /// Every other state is "not working" with a concise reason.
    /// </summary>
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
        Failed,
        Unknown,
        Testing,
        PaymentRequired,
        Cancelled
    }

    public sealed class ModelVerificationResult
    {
        public string ModelId { get; set; }
        public ModelVerificationState State { get; set; }
        /// <summary>Stable machine category (e.g. AUTH_ERROR), never a provider body.</summary>
        public string ErrorCategory { get; set; }
        public int? HttpStatus { get; set; }
        public long LatencyMs { get; set; }
        public string Summary { get; set; }
        public bool ToolCallingVerified { get; set; }
        public string ToolTransport { get; set; }

        public bool Working { get { return State == ModelVerificationState.Working && ToolCallingVerified; } }
        public bool IsFinal
        {
            get
            {
                return State != ModelVerificationState.Unknown &&
                       State != ModelVerificationState.Testing;
            }
        }
    }

    public enum ConnectionTestState
    {
        Connected,
        CatalogUnavailable,
        AuthenticationFailed,
        PaymentRequired,
        RateLimited,
        TimedOut,
        NetworkFailed,
        PrivacyBlocked,
        ProviderRejected
    }

    public sealed class ConnectionTestResult
    {
        public ConnectionTestState State { get; set; }
        public bool EndpointReachable { get; set; }
        public bool CatalogAvailable { get; set; }
        public IReadOnlyList<string> DiscoveredModels { get; set; }
        public string ErrorCategory { get; set; }
        public int? HttpStatus { get; set; }
        public long LatencyMs { get; set; }
        public string Summary { get; set; }

        public int ModelCount
        {
            get { return DiscoveredModels != null ? DiscoveredModels.Count : 0; }
        }

        /// <summary>
        /// A hard connection failure (bad key, no credit, quota, network,
        /// timeout, privacy) would fail identically for every model, so
        /// probing each one would only burn quota. CatalogUnavailable is
        /// NOT hard: many custom endpoints omit /models while inference
        /// works, so manual models are still probed.
        /// </summary>
        public bool BlocksModelProbes
        {
            get
            {
                return State == ConnectionTestState.AuthenticationFailed ||
                       State == ConnectionTestState.PaymentRequired ||
                       State == ConnectionTestState.RateLimited ||
                       State == ConnectionTestState.TimedOut ||
                       State == ConnectionTestState.NetworkFailed ||
                       State == ConnectionTestState.PrivacyBlocked;
            }
        }

        public bool ListingUnsupported
        {
            get
            {
                return State == ConnectionTestState.CatalogUnavailable;
            }
        }
    }

    public sealed class ModelTestRunResult
    {
        public ConnectionTestResult Connection { get; set; }
        public IReadOnlyList<ModelVerificationResult> Results { get; set; }
        /// <summary>The model that was selected before the run; never auto-switched.</summary>
        public string SelectedModelId { get; set; }
        public bool Cancelled { get; set; }
        /// <summary>True when more models were detected than the bounded cap allows testing.</summary>
        public bool Truncated { get; set; }
        public int DetectedCount { get; set; }
    }

    /// <summary>
    /// The single Settings "Test model(s)" pipeline, shared by preset and
    /// Custom (OpenAI/Anthropic/Gemini-compatible) providers:
    ///   1. one connection/catalog request (also Detect's logic),
    ///   2. then exactly one minimal probe per candidate model — the
    ///      selected model is part of that set, never retested separately,
    ///   3. bounded concurrency, a per-model timeout, and overall Stop
    ///      cancellation that keeps finished results and marks the rest.
    /// Pure orchestration: provider access is injected, so the whole flow
    /// is testable with a mocked provider and no network, key or Office.
    /// Synthetic probes never include Office document content.
    /// </summary>
    public static class ModelTestPipeline
    {
        public const int MaxModelsToTest = 100;
        public const int DefaultMaxConcurrency = 3;
        public static readonly TimeSpan DefaultPerModelTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Candidate set for one run: every detected model plus the
        /// selected/manual model (even when the endpoint lists nothing),
        /// de-duplicated ordinally so no model is probed twice. The
        /// selected model is guaranteed inside the cap and tested first
        /// so its status lands early; the rest keep catalog order.
        /// </summary>
        public static List<string> Candidates(
            IEnumerable<string> detected, string selectedModel, out bool truncated)
        {
            var ordered = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string selected = (selectedModel ?? "").Trim();
            if (selected.Length > 0 && seen.Add(selected)) ordered.Add(selected);
            foreach (string id in detected ?? Enumerable.Empty<string>())
            {
                string model = (id ?? "").Trim();
                if (model.Length > 0 && seen.Add(model)) ordered.Add(model);
            }
            truncated = ordered.Count > MaxModelsToTest;
            if (truncated) ordered = ordered.Take(MaxModelsToTest).ToList();
            return ordered;
        }

        /// <summary>Pre-test rows for Detect: every model, status unknown.</summary>
        public static List<ModelVerificationResult> UnknownResults(IEnumerable<string> models)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rows = new List<ModelVerificationResult>();
            foreach (string id in models ?? Enumerable.Empty<string>())
            {
                string model = (id ?? "").Trim();
                if (model.Length == 0 || !seen.Add(model)) continue;
                rows.Add(new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Unknown,
                    Summary = "Not tested yet."
                });
            }
            return rows;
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

        /// <summary>Concise status mapping for provider HTTP failures.</summary>
        public static ModelVerificationState StateForHttpStatus(int statusCode)
        {
            switch (statusCode)
            {
                case 401:
                case 403: return ModelVerificationState.AccessDenied;
                case 402: return ModelVerificationState.PaymentRequired;
                case 404: return ModelVerificationState.NotFoundOrUnavailable;
                case 408: return ModelVerificationState.TimedOut;
                case 429: return ModelVerificationState.RateLimited;
                default: return ModelVerificationState.Failed;
            }
        }

        public static bool IsListingUnsupportedStatus(int statusCode)
        {
            // No catalog route on this endpoint (common for custom
            // Anthropic/Gemini-compatible servers): manual entry fallback.
            return statusCode == 404 || statusCode == 405 || statusCode == 501;
        }

        private static ModelVerificationState StateForConnection(ConnectionTestResult connection)
        {
            switch (connection.State)
            {
                case ConnectionTestState.AuthenticationFailed: return ModelVerificationState.AccessDenied;
                case ConnectionTestState.PaymentRequired: return ModelVerificationState.PaymentRequired;
                case ConnectionTestState.RateLimited: return ModelVerificationState.RateLimited;
                case ConnectionTestState.TimedOut: return ModelVerificationState.TimedOut;
                case ConnectionTestState.NetworkFailed: return ModelVerificationState.NetworkFailed;
                case ConnectionTestState.PrivacyBlocked: return ModelVerificationState.PrivacyBlocked;
                default: return ModelVerificationState.Failed;
            }
        }

        /// <param name="connectionProbe">One catalog/connection request; may
        /// return freshly detected models, which join the candidate set so
        /// Test model(s) alone verifies everything the endpoint lists.</param>
        /// <param name="modelProbe">Exactly one minimal probe for one model.</param>
        /// <param name="onCandidates">Called once after the connection step
        /// with the final candidate list (UI renders Testing rows).</param>
        /// <param name="onResult">Called per finished model, serialized.</param>
        public static async Task<ModelTestRunResult> RunAsync(
            IEnumerable<string> detectedModels,
            string selectedModel,
            Func<CancellationToken, Task<ConnectionTestResult>> connectionProbe,
            Func<string, CancellationToken, Task<ModelVerificationResult>> modelProbe,
            Action<IReadOnlyList<string>, ConnectionTestResult> onCandidates,
            Action<ModelVerificationResult, int, int> onResult,
            int maxConcurrency,
            TimeSpan perModelTimeout,
            CancellationToken ct)
        {
            if (connectionProbe == null) throw new ArgumentNullException("connectionProbe");
            if (modelProbe == null) throw new ArgumentNullException("modelProbe");
            if (maxConcurrency < 1) maxConcurrency = 1;
            if (maxConcurrency > 8) maxConcurrency = 8;
            if (perModelTimeout <= TimeSpan.Zero) perModelTimeout = DefaultPerModelTimeout;

            string selected = (selectedModel ?? "").Trim();
            var detected = (detectedModels ?? Enumerable.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.Ordinal).ToList();

            ConnectionTestResult connection;
            try
            {
                connection = await connectionProbe(ct).ConfigureAwait(false)
                    ?? new ConnectionTestResult
                    {
                        State = ConnectionTestState.ProviderRejected,
                        Summary = "Provider returned no connection result."
                    };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                bool ignored;
                var pending = Candidates(detected, selected, out ignored);
                return new ModelTestRunResult
                {
                    Connection = new ConnectionTestResult
                    {
                        State = ConnectionTestState.ProviderRejected,
                        Summary = "Stopped before the connection test finished."
                    },
                    Results = pending.Select(m => CancelledResult(m)).ToList(),
                    SelectedModelId = selected,
                    Cancelled = true,
                    DetectedCount = detected.Count
                };
            }

            // Freshly listed models join the set: one action verifies all
            // detected models even when Detect was never pressed.
            if (connection.DiscoveredModels != null)
            {
                foreach (string id in connection.DiscoveredModels)
                {
                    string model = (id ?? "").Trim();
                    if (model.Length > 0 && !detected.Contains(model)) detected.Add(model);
                }
            }

            bool truncated;
            var candidates = Candidates(detected, selected, out truncated);
            if (onCandidates != null)
            {
                try { onCandidates(candidates, connection); } catch { }
            }

            var results = new ModelVerificationResult[candidates.Count];
            int completed = 0;
            var callbackGate = new object();
            Action<ModelVerificationResult> publish = result =>
            {
                lock (callbackGate)
                {
                    completed++;
                    if (onResult != null)
                    {
                        try { onResult(result, completed, candidates.Count); } catch { }
                    }
                }
            };

            if (connection.BlocksModelProbes)
            {
                // Same failure for every model: mark all without spending
                // one request per model on a known-dead connection.
                for (int i = 0; i < candidates.Count; i++)
                {
                    results[i] = new ModelVerificationResult
                    {
                        ModelId = candidates[i],
                        State = StateForConnection(connection),
                        ErrorCategory = connection.ErrorCategory,
                        HttpStatus = connection.HttpStatus,
                        LatencyMs = connection.LatencyMs,
                        Summary = connection.Summary
                    };
                    publish(results[i]);
                }
                return Run(connection, results, selected, false, truncated, detected.Count);
            }

            using (var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency))
            {
                var tasks = new List<Task>();
                for (int i = 0; i < candidates.Count; i++)
                {
                    int index = i;
                    string model = candidates[i];
                    tasks.Add(Task.Run(async () =>
                    {
                        bool entered = false;
                        try
                        {
                            await gate.WaitAsync(ct).ConfigureAwait(false);
                            entered = true;
                            results[index] = await ProbeOneAsync(
                                model, modelProbe, perModelTimeout, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            results[index] = CancelledResult(model);
                        }
                        catch (Exception)
                        {
                            // A probe fault must not fault the whole run or
                            // leak provider text; the row says Failed.
                            results[index] = new ModelVerificationResult
                            {
                                ModelId = model,
                                State = ModelVerificationState.Failed,
                                ErrorCategory = "CORE_ERROR",
                                Summary = "Model test failed unexpectedly."
                            };
                        }
                        finally
                        {
                            if (entered) gate.Release();
                        }
                        publish(results[index]);
                    }));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            bool cancelled = ct.IsCancellationRequested &&
                results.Any(r => r != null && r.State == ModelVerificationState.Cancelled);
            return Run(connection, results, selected, cancelled, truncated, detected.Count);
        }

        private static async Task<ModelVerificationResult> ProbeOneAsync(
            string model,
            Func<string, CancellationToken, Task<ModelVerificationResult>> modelProbe,
            TimeSpan perModelTimeout,
            CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            using (var perModel = new CancellationTokenSource(perModelTimeout))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, perModel.Token))
            {
                try
                {
                    var result = await modelProbe(model, linked.Token).ConfigureAwait(false);
                    sw.Stop();
                    if (result == null)
                        return new ModelVerificationResult
                        {
                            ModelId = model,
                            State = ModelVerificationState.Failed,
                            ErrorCategory = "PROVIDER_ERROR",
                            LatencyMs = sw.ElapsedMilliseconds,
                            Summary = "Model returned no test result."
                        };
                    result.ModelId = model;
                    if (result.LatencyMs <= 0) result.LatencyMs = sw.ElapsedMilliseconds;
                    return result;
                }
                catch (OperationCanceledException)
                {
                    sw.Stop();
                    if (ct.IsCancellationRequested) throw;
                    return new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.TimedOut,
                        ErrorCategory = "TIMEOUT",
                        LatencyMs = sw.ElapsedMilliseconds,
                        Summary = "Timed out."
                    };
                }
            }
        }

        private static ModelVerificationResult CancelledResult(string model)
        {
            return new ModelVerificationResult
            {
                ModelId = model,
                State = ModelVerificationState.Cancelled,
                Summary = "Stopped before this model was tested."
            };
        }

        private static ModelTestRunResult Run(
            ConnectionTestResult connection,
            ModelVerificationResult[] results,
            string selected,
            bool cancelled,
            bool truncated,
            int detectedCount)
        {
            return new ModelTestRunResult
            {
                Connection = connection,
                Results = results.Where(r => r != null).ToList(),
                SelectedModelId = selected,
                Cancelled = cancelled,
                Truncated = truncated,
                DetectedCount = detectedCount
            };
        }
    }
}
