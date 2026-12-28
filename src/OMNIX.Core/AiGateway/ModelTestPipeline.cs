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
        /// <summary>True when this row came from the short-lived
        /// probe cache instead of a fresh provider request.</summary>
        public bool FromCache { get; set; }
        /// <summary>Model id the provider actually answered with, when
        /// it reported one different from the requested id (router
        /// alias / gateway substitution). Null when it matched or was
        /// not reported; evidence must never silently attribute a
        /// substituted model's verdict to the requested id.</summary>
        public string ActualModelId { get; set; }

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
        /// A hard connection failure (bad key, no credit, network,
        /// timeout, privacy) would fail identically for every model, so
        /// probing each one would only burn quota. CatalogUnavailable is
        /// NOT hard: many custom endpoints omit /models while inference
        /// works, so manual models are still probed. RateLimited is NOT
        /// hard either: free-tier quotas are per model, so a catalog 429
        /// says nothing about the selected model's inference quota;
        /// RunAsync probes only the selected model then.
        /// </summary>
        /// <summary>Configuration was rejected locally before any
        /// request (bad Base URL/account): every probe would fail
        /// identically without reaching the provider.</summary>
        public bool ConfigurationRejected { get; set; }

        public bool BlocksModelProbes
        {
            get
            {
                return ConfigurationRejected ||
                       State == ConnectionTestState.AuthenticationFailed ||
                       State == ConnectionTestState.PaymentRequired ||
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
        /// <summary>Rows served from the probe cache (no request).</summary>
        public int CachedCount { get; set; }
        /// <summary>True when more models were detected than the bounded cap allows testing.</summary>
        public bool Truncated { get; set; }
        public int DetectedCount { get; set; }
        /// <summary>Candidates cut by the bounded cap (never probed);
        /// the UI summary reports them instead of implying every
        /// detected model was tested.</summary>
        public int UntestedCount { get; set; }
        /// <summary>Candidates that were never probed because the
        /// connection step blocked probing (401/402/429/...) or
        /// Stop landed before probing. Distinct from cap-untested:
        /// the summary must not read "0/33 Working" as if 33 models
        /// were individually tested and failed.</summary>
        public int NotProbedCount { get; set; }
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
        // Cross-run bound: abandoned probes from a stopped/timed-out
        // run still count against the provider, so a fresh run must
        // not stack a second full set on top of them.
        private static readonly SemaphoreSlim GlobalProbeGate =
            new SemaphoreSlim(8, 8);

        public const int MaxModelsToTest = 100;
        // Speed lane (Ali: 33 models, 10 probes cancelled at ~15 s,
        // test ~60 s): 3-wide probing made hanging models dominate
        // (ceil(10/3)*15 s of pure timeout). 6-wide tiny probes are
        // still bounded; a 429 is classified honestly per model.
        public const int DefaultMaxConcurrency = 6;
        public static readonly TimeSpan DefaultPerModelTimeout = TimeSpan.FromSeconds(15);
        /// <summary>Non-selected models get a shorter cap: the
        /// selected model (the one the user will actually run)
        /// keeps the full timeout, catalog neighbours that hang
        /// are classified TimedOut sooner instead of stalling the
        /// whole run. Selecting one and retesting gives it the
        /// full timeout, so no model is permanently misjudged.</summary>
        public static readonly TimeSpan NonSelectedTimeoutCap = TimeSpan.FromSeconds(8);
        /// <summary>Hard ceiling: CancellationTokenSource throws
        /// beyond ~24.8 days, which failed every probe unrun.</summary>
        public static readonly TimeSpan MaxPerModelTimeout = TimeSpan.FromMinutes(5);

        public static TimeSpan TimeoutFor(string model, string selectedModel,
            TimeSpan perModelTimeout)
        {
            if (perModelTimeout <= TimeSpan.Zero)
                perModelTimeout = DefaultPerModelTimeout;
            if (perModelTimeout > MaxPerModelTimeout)
                perModelTimeout = MaxPerModelTimeout;
            bool selected = !string.IsNullOrWhiteSpace(selectedModel) &&
                string.Equals((model ?? "").Trim(), selectedModel.Trim(),
                    StringComparison.Ordinal);
            if (selected || perModelTimeout <= NonSelectedTimeoutCap)
                return perModelTimeout;
            return NonSelectedTimeoutCap;
        }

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
            int untested;
            return Candidates(detected, selectedModel, out truncated,
                out untested);
        }

        public static List<string> Candidates(
            IEnumerable<string> detected, string selectedModel,
            out bool truncated, out int untested)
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
            // Free models first inside the cap: a custom catalog
            // listing :free ids past position 100 otherwise burns
            // probes on paid models and never tests the free ones.
            // Selected stays first; relative order otherwise stable.
            if (ordered.Count > MaxModelsToTest)
            {
                var head = ordered.Take(selected.Length > 0 ? 1 : 0);
                var rest = ordered.Skip(selected.Length > 0 ? 1 : 0)
                    .OrderBy(id => ProviderPresets.IsFreeModelId(id)
                        ? 0 : 1)
                    .ToList();
                ordered = head.Concat(rest).ToList();
            }
            truncated = ordered.Count > MaxModelsToTest;
            untested = truncated ? ordered.Count - MaxModelsToTest : 0;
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
            // Trim before de-duplicating: " model " from a catalog and
            // "model" typed manually are one option, not two rows that
            // probe the same model twice.
            var options = (discovered ?? Enumerable.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.Ordinal).Take(5000).ToList();
            // A manually entered model need not be advertised by the server's catalog.
            string selected = (current ?? "").Trim();
            if (selected.Length > 0 && !options.Contains(selected))
            {
                options.Insert(0, selected);
                // The selected model stays inside the cap, never 5001 rows.
                if (options.Count > 5000) options.RemoveAt(options.Count - 1);
            }
            return options;
        }

        /// <summary>Rows the Settings model list renders. Catalogs
        /// legitimately reach 5,000 models but only a bounded page
        /// renders; previously the page was simply the alphabetically
        /// first 500, so every model past it was unselectable and
        /// unkeepable except by typing its exact ID, and the selected
        /// model itself could be invisible. Filter by the search
        /// query FIRST, then order pinned rows (selected, then kept)
        /// ahead of the cap, then working, then name. hiddenCount is
        /// the exact filtered remainder the footer reports.</summary>
        public static List<ModelVerificationResult> VisibleModelRows(
            IEnumerable<ModelVerificationResult> rows, string query,
            string selectedModelId, IEnumerable<string> keptModelIds,
            int cap, out int hiddenCount)
        {
            if (cap <= 0) cap = 500;
            string q = (query ?? "").Trim();
            var kept = new HashSet<string>(
                keptModelIds ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            string selected = (selectedModelId ?? "").Trim();
            var filtered = (rows ?? Enumerable.Empty<ModelVerificationResult>())
                .Where(x => x != null && !string.IsNullOrEmpty(x.ModelId))
                .Where(x => q.Length == 0 ||
                    x.ModelId.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(x => selected.Length > 0 &&
                    string.Equals(x.ModelId, selected,
                        StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => kept.Contains(x.ModelId))
                .ThenByDescending(x => x.Working)
                .ThenBy(x => x.ModelId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            hiddenCount = Math.Max(0, filtered.Count - cap);
            return filtered.Take(cap).ToList();
        }

        /// <summary>Rows at Test start. The candidate set is capped
        /// (100) but the catalog is not: clearing every row and
        /// inserting only candidates destroyed the Detect list, so
        /// models past the cap could no longer be browsed, kept or
        /// searched, and re-running Test re-probed the same first
        /// 99. Keep every discovered model as a row (previous
        /// verdict preserved, Unknown when never tested); only
        /// candidates flip to Testing. Rows no longer discovered
        /// and not candidates are pruned.</summary>
        public static Dictionary<string, ModelVerificationResult>
            MergeTestRows(
                IDictionary<string, ModelVerificationResult> existing,
                IEnumerable<string> discovered,
                IEnumerable<string> candidates)
        {
            var candidateSet = new HashSet<string>(
                (candidates ?? Enumerable.Empty<string>())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x.Trim()),
                StringComparer.Ordinal);
            var merged = new Dictionary<string, ModelVerificationResult>(
                StringComparer.Ordinal);
            foreach (string raw in discovered ??
                     Enumerable.Empty<string>())
            {
                string id = (raw ?? "").Trim();
                if (id.Length == 0 || merged.ContainsKey(id)) continue;
                ModelVerificationResult prior;
                if (existing != null &&
                    existing.TryGetValue(id, out prior) && prior != null &&
                    !candidateSet.Contains(id))
                    merged[id] = prior;
                else
                    merged[id] = new ModelVerificationResult
                    {
                        ModelId = id,
                        State = candidateSet.Contains(id)
                            ? ModelVerificationState.Testing
                            : ModelVerificationState.Unknown,
                        Summary = candidateSet.Contains(id)
                            ? null : "Not tested yet."
                    };
            }
            foreach (string id in candidateSet)
                if (!merged.ContainsKey(id))
                    merged[id] = new ModelVerificationResult
                    {
                        ModelId = id,
                        State = ModelVerificationState.Testing
                    };
            return merged;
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
                case 408:
                // Upstream gateway timeouts classify like the mapper's
                // provider_timeout, not a generic failure.
                case 504:
                case 524: return ModelVerificationState.TimedOut;
                case 429: return ModelVerificationState.RateLimited;
                case 400:
                case 422: return ModelVerificationState.Incompatible;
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
        /// <param name="cachedResult">Optional short-lived probe
        /// cache lookup (speed lane): a fresh Working/TextOnly row
        /// for a NON-selected model is published without a new
        /// provider request. The selected model is always probed
        /// fresh; failures are never served from cache.</param>
        public static async Task<ModelTestRunResult> RunAsync(
            IEnumerable<string> detectedModels,
            string selectedModel,
            Func<CancellationToken, Task<ConnectionTestResult>> connectionProbe,
            Func<string, CancellationToken, Task<ModelVerificationResult>> modelProbe,
            Action<IReadOnlyList<string>, ConnectionTestResult> onCandidates,
            Action<ModelVerificationResult, int, int> onResult,
            int maxConcurrency,
            TimeSpan perModelTimeout,
            CancellationToken ct,
            Func<string, ModelVerificationResult> cachedResult = null)
        {
            if (connectionProbe == null) throw new ArgumentNullException("connectionProbe");
            if (modelProbe == null) throw new ArgumentNullException("modelProbe");
            if (maxConcurrency < 1) maxConcurrency = 1;
            if (maxConcurrency > 8) maxConcurrency = 8;
            if (perModelTimeout <= TimeSpan.Zero) perModelTimeout = DefaultPerModelTimeout;
            if (perModelTimeout > MaxPerModelTimeout) perModelTimeout = MaxPerModelTimeout;

            string selected = (selectedModel ?? "").Trim();
            var detected = (detectedModels ?? Enumerable.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.Ordinal).ToList();

            ConnectionTestResult connection;
            try
            {
                connection = await AwaitWithCancellationAsync(
                    () => connectionProbe(ct), ct).ConfigureAwait(false)
                    ?? new ConnectionTestResult
                    {
                        State = ConnectionTestState.ProviderRejected,
                        Summary = "Provider returned no connection result."
                    };
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                // A generic connection fault (adapter/config crash,
                // not an OmnixException) used to escape RunAsync and
                // fault the whole Test run with no rows at all. It is
                // a connection failure: every candidate row says so,
                // no model is probed against a broken connection,
                // and only the exception TYPE is surfaced.
                bool truncatedEarly;
                int untestedEarly;
                var pending = Candidates(detected, selected,
                    out truncatedEarly, out untestedEarly);
                return new ModelTestRunResult
                {
                    Connection = new ConnectionTestResult
                    {
                        State = ConnectionTestState.ProviderRejected,
                        ErrorCategory = "CORE_ERROR",
                        Summary = "Connection test failed unexpectedly (" +
                            ex.GetType().Name + ")."
                    },
                    Results = pending.Select(m => new ModelVerificationResult
                    {
                        ModelId = m,
                        State = ModelVerificationState.Failed,
                        ErrorCategory = "CORE_ERROR",
                        Summary = "Not tested: the connection test " +
                            "failed unexpectedly (" +
                            ex.GetType().Name + ")."
                    }).ToList(),
                    SelectedModelId = selected,
                    Cancelled = false,
                    // Accounting reconciles on this exit too:
                    // detected = rows + cap-untested, none probed.
                    Truncated = truncatedEarly,
                    UntestedCount = untestedEarly,
                    NotProbedCount = pending.Count,
                    DetectedCount = detected.Count
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                bool cancelTruncated;
                int cancelUntested;
                var pending = Candidates(detected, selected,
                    out cancelTruncated, out cancelUntested);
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
                    // Accounting must reconcile on every exit:
                    // detected = rows + cap-untested, and no
                    // candidate was probed.
                    Truncated = cancelTruncated,
                    UntestedCount = cancelUntested,
                    NotProbedCount = pending.Count,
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
            int untested;
            var candidates = Candidates(detected, selected, out truncated,
                out untested);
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

            if (connection.State == ConnectionTestState.PrivacyBlocked)
            {
                // Privacy refusal is final for every model: no probe may
                // be sent at all, and prior cached evidence is not
                // retained under a privacy refusal. (Catalog
                // auth/timeout/network/payment failures are NOT
                // inference evidence -- see below.)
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
                var blockedRun = Run(connection, results, selected,
                    ct.IsCancellationRequested, truncated,
                    detected.Count, untested);
                blockedRun.NotProbedCount = candidates.Count;
                return blockedRun;
            }

            if (connection.ConfigurationRejected ||
                (connection.State == ConnectionTestState.AuthenticationFailed &&
                 !connection.EndpointReachable) ||
                connection.State == ConnectionTestState.PaymentRequired)
            {
                // Hard connection failure: no model is probed and
                // (catalog-only auth failure with a reachable endpoint
                // falls through to probe-selected-only below)
                // cached rows are invalidated, never retained.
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
                var hardRun = Run(connection, results, selected,
                    ct.IsCancellationRequested, truncated,
                    detected.Count, untested);
                hardRun.NotProbedCount = candidates.Count;
                hardRun.CachedCount = 0;
                return hardRun;
            }

            // RateLimited/TimedOut are TRANSIENT: a fresh
            // Working/TextOnly verdict from minutes ago is not
            // disproven by a quota refill window, and overwriting
            // it destroyed the only evidence the user had. Those
            // non-selected rows are retained, labelled cached, with
            // an explicit warning. Auth/payment/network failures
            // invalidate prior evidence and still overwrite.
            bool transient =
                connection.State == ConnectionTestState.RateLimited ||
                connection.State == ConnectionTestState.TimedOut;
            int retained = 0;
            Func<string, ModelVerificationResult> retainedCached = model =>
            {
                if (!transient || cachedResult == null) return null;
                ModelVerificationResult cached = null;
                try { cached = cachedResult(model); } catch { }
                if (cached == null ||
                    (cached.State != ModelVerificationState.Working &&
                     cached.State != ModelVerificationState.TextOnly))
                    return null;
                cached.ModelId = model;
                cached.FromCache = true;
                cached.Summary = (cached.Summary ?? "") +
                    " Warning: retained from the recent probe " +
                    "cache; the fresh connection was " +
                    (connection.State ==
                        ConnectionTestState.RateLimited
                        ? "rate-limited" : "timed out") +
                    ", so this row was not re-verified now.";
                return cached;
            };

            if (connection.BlocksModelProbes)
            {
                // Catalog auth/timeout/network/payment failure says
                // nothing about inference for the selected/manual model
                // (admin-scoped catalog, catalog-only timeout): probe
                // only the selected model fresh, other rows stay
                // honestly Unknown -- same rule as catalog 429 below.
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (string.Equals(candidates[i], selected,
                            StringComparison.Ordinal)) continue;
                    var retainedRow = retainedCached(candidates[i]);
                    if (retainedRow != null) retained++;
                    results[i] = retainedRow ?? new ModelVerificationResult
                    {
                        ModelId = candidates[i],
                        State = ModelVerificationState.Unknown,
                        ErrorCategory = connection.ErrorCategory,
                        HttpStatus = connection.HttpStatus,
                        Summary = "Catalog check failed; model not tested."
                    };
                    publish(results[i]);
                }
            }
            if (connection.State == ConnectionTestState.RateLimited)
            {
                // Catalog 429, per-model quotas: probe only the selected
                // model; other rows stay honestly Unknown, never final
                // RateLimited on zero per-model evidence.
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (string.Equals(candidates[i], selected,
                            StringComparison.Ordinal)) continue;
                    var retainedRow = retainedCached(candidates[i]);
                    if (retainedRow != null) retained++;
                    results[i] = retainedRow ?? new ModelVerificationResult
                    {
                        ModelId = candidates[i],
                        State = ModelVerificationState.Unknown,
                        ErrorCategory = connection.ErrorCategory,
                        HttpStatus = connection.HttpStatus,
                        Summary = "Catalog rate-limited; model not tested."
                    };
                    publish(results[i]);
                }
            }

            int cachedCount = retained;
            if (cachedResult != null)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    string model = candidates[i];
                    if (results[i] != null) continue;
                    if (string.Equals(model, selected, StringComparison.Ordinal))
                        continue;
                    ModelVerificationResult cached = null;
                    try { cached = cachedResult(model); } catch { }
                    // Only stable positive evidence may skip a probe.
                    // Working counts only with verified tool calling
                    // (cached.Working); a Working-state row without it
                    // is not stable positive evidence.
                    if (cached == null ||
                        (!cached.Working &&
                         cached.State != ModelVerificationState.TextOnly))
                        continue;
                    cached.ModelId = model;
                    cached.FromCache = true;
                    results[i] = cached;
                    cachedCount++;
                    publish(cached);
                }
            }

            // Not disposed: a probe abandoned at its timeout may
            // still hold a slot (below) after this run returns, and
            // releasing a disposed semaphore would fault that
            // continuation. The gate is tiny and per-run.
            var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
            {
                var tasks = new List<Task>();
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (results[i] != null) continue;
                    int index = i;
                    string model = candidates[i];
                    tasks.Add(Task.Run(async () =>
                    {
                        bool entered = false;
                        bool enteredGlobal = false;
                        Task abandoned = null;
                        try
                        {
                            await gate.WaitAsync(ct).ConfigureAwait(false);
                            entered = true;
                            await GlobalProbeGate.WaitAsync(ct).ConfigureAwait(false);
                            enteredGlobal = true;
                            results[index] = await ProbeOneAsync(
                                model, modelProbe,
                                TimeoutFor(model, selected, perModelTimeout),
                                ct, task => abandoned = task).ConfigureAwait(false);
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
                        publish(results[index]);
                        // The concurrency bound counts ACTUAL provider
                        // calls: a probe abandoned at its per-model
                        // timeout/Stop is still running (and counted
                        // by the provider), so its slot is released
                        // only when it really finishes — releasing at
                        // abandonment let the next probes pile onto a
                        // provider already at the bound.
                        Action release = () =>
                        {
                            if (enteredGlobal) GlobalProbeGate.Release();
                            if (entered) gate.Release();
                        };
                        if (abandoned != null && !abandoned.IsCompleted)
                            _ = abandoned.ContinueWith(
                                task => { var observed = task.Exception; release(); },
                                CancellationToken.None,
                                TaskContinuationOptions.ExecuteSynchronously,
                                TaskScheduler.Default);
                        else release();
                    }));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            // Transient connection + selected probe did not verify:
            // retain its cached row with the warning instead of
            // overwriting it with a non-verdict.
            if (transient)
            {
                for (int i = 0; i < results.Length; i++)
                {
                    if (results[i] == null || results[i].FromCache ||
                        !string.Equals(candidates[i], selected,
                            StringComparison.Ordinal))
                        continue;
                    if (results[i].Working ||
                        results[i].State ==
                            ModelVerificationState.TextOnly)
                        continue;
                    var retainedSelected =
                        retainedCached(candidates[i]);
                    if (retainedSelected != null)
                    {
                        results[i] = retainedSelected;
                        cachedCount++;
                        publish(results[i]);
                    }
                }
            }

            // Only a fresh 401 proves the key itself is dead for
            // EVERY model. 403 (model entitlement/region) and 402
            // (paid model) are routinely model-specific while free
            // neighbours still work; invalidating their cached
            // Working rows destroyed valid verdicts.
            var keyFailure = results.FirstOrDefault(r => r != null &&
                !r.FromCache &&
                r.State == ModelVerificationState.AccessDenied &&
                ((r.HttpStatus.HasValue && r.HttpStatus.Value == 401) ||
                 // No HTTP status + AUTH_ERROR: embedded auth
                 // rejection of the key itself, not a 403
                 // entitlement answer.
                 (!r.HttpStatus.HasValue &&
                  r.ErrorCategory == "AUTH_ERROR")));
            if (keyFailure != null)
            {
                for (int i = 0; i < results.Length; i++)
                {
                    if (results[i] == null || !results[i].FromCache) continue;
                    results[i] = new ModelVerificationResult
                    {
                        ModelId = results[i].ModelId,
                        State = keyFailure.State,
                        ErrorCategory = keyFailure.ErrorCategory,
                        HttpStatus = keyFailure.HttpStatus,
                        LatencyMs = keyFailure.LatencyMs,
                        Summary = keyFailure.Summary
                    };
                    cachedCount--;
                    // Correction must reach the UI stream too:
                    // the cached Working row was already published.
                    publish(results[i]);
                }
            }

            // A fresh RateLimited/TimedOut probe beside retained
            // cached rows: the cached verdicts stay (transient quota
            // does not disprove them) but must carry the warning, or
            // the list reads as if everything was just re-verified.
            var transientFailure = results.FirstOrDefault(r => r != null &&
                !r.FromCache &&
                (r.State == ModelVerificationState.RateLimited ||
                 r.State == ModelVerificationState.TimedOut));
            if (transientFailure != null)
            {
                for (int i = 0; i < results.Length; i++)
                {
                    if (results[i] == null || !results[i].FromCache)
                        continue;
                    if ((results[i].Summary ?? "").IndexOf(
                            "not re-verified",
                            StringComparison.Ordinal) >= 0)
                        continue;
                    results[i].Summary = (results[i].Summary ?? "") +
                        " Warning: retained from the recent probe " +
                        "cache while a fresh probe was " +
                        (transientFailure.State ==
                            ModelVerificationState.RateLimited
                            ? "rate-limited" : "timed out") +
                        "; this row was not re-verified now.";
                }
            }

            bool cancelled = ct.IsCancellationRequested &&
                results.Any(r => r != null && r.State == ModelVerificationState.Cancelled);
            var run = Run(connection, results, selected, cancelled, truncated, detected.Count, untested);
            run.CachedCount = cachedCount;
            return run;
        }

        private static async Task<ModelVerificationResult> ProbeOneAsync(
            string model,
            Func<string, CancellationToken, Task<ModelVerificationResult>> modelProbe,
            TimeSpan perModelTimeout,
            CancellationToken ct,
            Action<Task> registerAbandoned = null)
        {
            var sw = Stopwatch.StartNew();
            using (var perModel = new CancellationTokenSource(perModelTimeout))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, perModel.Token))
            {
                try
                {
                    // Await with abandonment: the per-model timeout (and
                    // Stop) must release this row even when an adapter
                    // ignores its token (hung socket read, sync block).
                    // The abandoned probe's late fault is observed and
                    // its result discarded, never published.
                    var result = await AwaitWithCancellationAsync(
                        () => modelProbe(model, linked.Token), linked.Token,
                        registerAbandoned)
                        .ConfigureAwait(false);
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

        // Cancellation releases the waiter, not the remote work: the
        // abandoned task keeps running to its own bound (HttpClient
        // timeout) but cannot publish a result or fault unobserved.
        private static async Task<T> AwaitWithCancellationAsync<T>(
            Func<Task<T>> start, CancellationToken ct,
            Action<Task> registerAbandoned = null)
        {
            if (start == null) throw new ArgumentNullException("start");
            ct.ThrowIfCancellationRequested();
            // Start on a pool thread: a probe that blocks synchronously
            // before returning its Task must not block the waiter either.
            Task<T> pending = Task.Run(start);
            if (registerAbandoned != null) registerAbandoned(pending);
            _ = pending.ContinueWith(task => { var observed = task.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted |
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            ct.ThrowIfCancellationRequested();
            if (!ct.CanBeCanceled)
                return await pending.ConfigureAwait(false);
            var cancelled = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() => cancelled.TrySetResult(true)))
            {
                await Task.WhenAny(pending, cancelled.Task).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return await pending.ConfigureAwait(false);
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
            int detectedCount,
            int untestedCount = 0)
        {
            return new ModelTestRunResult
            {
                Connection = connection,
                Results = results.Where(r => r != null).ToList(),
                SelectedModelId = selected,
                Cancelled = cancelled,
                Truncated = truncated,
                DetectedCount = detectedCount,
                UntestedCount = untestedCount
            };
        }
    }
}
