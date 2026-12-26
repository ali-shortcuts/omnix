using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Layer 7.5 — Privacy Mode enforced IN THE GATEWAY (not in the UI): before every cloud
    /// provider call the gateway checks the setting. LocalOnly + Cloud => request refused with a
    /// clear message. AskBeforeSending => explicit user confirmation via callback.
    /// </summary>
    public sealed class PrivacyGate
    {
        public Func<string, CancellationToken, Task<Tuple<bool, bool>>> CloudConfirmationCallback { get; set; }
        private readonly HashSet<string> _sessionApproved = new HashSet<string>(StringComparer.Ordinal);
        // Single-flight: concurrent sends to the same identity share
        // ONE confirmation dialog instead of stacking prompts (and
        // racing the remember-session write).
        private readonly Dictionary<string, Task<Tuple<bool, bool>>> _inFlight =
            new Dictionary<string, Task<Tuple<bool, bool>>>(StringComparer.Ordinal);

        private int _sessionEpoch;

        /// <summary>Consent epoch: incremented on every session reset
        /// (privacy change, document change). The gateway's per-request
        /// approval cache keys on it, so tightening privacy and then
        /// restoring it mid-request cannot resurrect a cached approval
        /// whose session consent was revoked in between.</summary>
        public int SessionEpoch
        {
            get { return System.Threading.Volatile.Read(ref _sessionEpoch); }
        }

        public void ResetSession()
        {
            lock (_sessionApproved) _sessionApproved.Clear();
            System.Threading.Interlocked.Increment(ref _sessionEpoch);
        }

        public Task<bool> EnsureAllowedAsync(IProviderAdapter provider)
        {
            return EnsureAllowedAsync(provider, null, CancellationToken.None);
        }

        /// <summary>Destination identity a remember-for-session
        /// approval is bound to. Cloudflare's account id IS the
        /// destination tenant (embedded in the URL), and a custom
        /// endpoint's ApiType changes the wire shape: approving
        /// account A / OpenAI mode must not silently approve
        /// account B / Anthropic mode after a Settings edit. A
        /// pinned endpoint (request-start BaseUrl) wins over the
        /// live setting so a mid-request edit cannot re-identify
        /// the endpoint actually being sent to.</summary>
        internal static string ApprovalIdentity(string providerId,
            OmnixSettings settings, string pinnedEndpoint)
        {
            string identity = providerId ?? "";
            if (settings == null) return identity;
            if (identity == "custom" || identity == "agentrouter")
            {
                var endpoint = settings.EndpointConfig(providerId);
                identity += "|" + (pinnedEndpoint ??
                    (endpoint != null ? endpoint.BaseUrl ?? "" : "")) +
                    "|" + (endpoint != null ? endpoint.ApiType ?? "" : "");
            }
            else if (identity == "cloudflare")
            {
                identity += "|" + (settings.CloudflareAccountId ?? "")
                    .Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(pinnedEndpoint))
                    identity += "|" + pinnedEndpoint;
            }
            return identity;
        }

        /// <param name="pinnedEndpoint">Base URL pinned at request
        /// start: a Settings endpoint change mid-request must not
        /// re-identify (or session-approve) a different endpoint
        /// than the one actually being sent to.</param>
        /// <param name="approvalIdentity">Full gateway approval
        /// identity (provider+model+endpoint+dialect+key
        /// fingerprint+privacy mode) when the caller computed one;
        /// the session cache binds to it, so a model/key switch
        /// cannot ride a remember-for-session approval.</param>
        /// <returns>True when the approval may be cached for the
        /// rest of the request (local, CloudAllowed, session-
        /// remembered). False for Allow-once: that approval covers
        /// THIS send only — the next agent round carries new tool
        /// results/document data and must ask again.</returns>
        public Task<bool> EnsureAllowedAsync(IProviderAdapter provider,
            string pinnedEndpoint, CancellationToken ct)
        {
            return EnsureAllowedAsync(provider, pinnedEndpoint, ct, null);
        }

        public async Task<bool> EnsureAllowedAsync(IProviderAdapter provider,
            string pinnedEndpoint, CancellationToken ct,
            string approvalIdentity)
        {
            if (provider == null || provider.Info.Kind == ProviderKind.Local) return true;

            PrivacyMode mode = SettingsManager.Instance.Settings.Privacy;
            if (mode == PrivacyMode.CloudAllowed) return true;

            if (mode == PrivacyMode.LocalOnly)
            {
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    Localization.Strings.T("S.Privacy.LocalOnlyBlocked").Replace("{0}", provider.Info.DisplayName),
                    "PrivacyMode=LocalOnly; requested provider=" + provider.Info.Id,
                    "Switch to a local AI provider (Ollama / LM Studio / loopback Custom) or change Privacy Mode in Settings.");
            }

            string computedIdentity = ApprovalIdentity(provider.Info.Id,
                SettingsManager.Instance.Settings, pinnedEndpoint);
            string identity = string.IsNullOrEmpty(approvalIdentity)
                ? computedIdentity : approvalIdentity;
            int epochAtDialog = SessionEpoch;
            lock (_sessionApproved) { if (_sessionApproved.Contains(identity)) return true; }

            if (CloudConfirmationCallback == null)
            {
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    "Cloud send requires confirmation but no confirmation handler is wired.",
                    "PrivacyGate", "Select Privacy Mode 'Cloud Allowed' or restart the panel.");
            }

            Task<Tuple<bool, bool>> pending;
            lock (_inFlight)
            {
                if (!_inFlight.TryGetValue(identity, out pending))
                {
                    pending = ConfirmOnceAsync(provider, identity, ct);
                    _inFlight[identity] = pending;
                }
            }
            Tuple<bool, bool> outcome;
            try { outcome = await pending.ConfigureAwait(true); }
            finally
            {
                lock (_inFlight)
                {
                    Task<Tuple<bool, bool>> current;
                    if (_inFlight.TryGetValue(identity, out current) &&
                        ReferenceEquals(current, pending) && pending.IsCompleted)
                        _inFlight.Remove(identity);
                }
            }
            // recheck after confirmation: tightening to LocalOnly or
            // replacing the custom endpoint in another host while the
            // dialog was open must win over the click, and a remember
            // approval must not resurrect one the tightening revoked.
            PrivacyMode modeAfter = SettingsManager.Instance.Settings.Privacy;
            string identityAfter = ApprovalIdentity(provider.Info.Id,
                SettingsManager.Instance.Settings, pinnedEndpoint);
            if (modeAfter == PrivacyMode.LocalOnly ||
                SessionEpoch != epochAtDialog ||
                !string.Equals(identityAfter, computedIdentity,
                    StringComparison.Ordinal))
            {
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    Localization.Strings.T("S.Privacy.LocalOnlyBlocked").Replace("{0}", provider.Info.DisplayName),
                    "PrivacyMode=LocalOnly after confirmation; requested provider=" + provider.Info.Id,
                    "Switch to a local AI provider (Ollama / LM Studio / loopback Custom) or change Privacy Mode in Settings.");
            }
            if (outcome == null || !outcome.Item1)
            {
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    "You declined sending this request to " + provider.Info.DisplayName + ".",
                    "PrivacyMode=AskBeforeSending; user declined.",
                    "Use a local AI provider, or change Privacy Mode in Settings.");
            }
            return outcome.Item2;
        }

        private async Task<Tuple<bool, bool>> ConfirmOnceAsync(
            IProviderAdapter provider, string identity,
            CancellationToken ct)
        {
            Tuple<bool, bool> result;
            using (UserWaitClock.Measure())
                result = await CloudConfirmationCallback(provider.Info.DisplayName, ct).ConfigureAwait(true);
            bool allowed = result != null && result.Item1;
            bool remember = result != null && result.Item2;
            if (allowed && remember)
            {
                lock (_sessionApproved) _sessionApproved.Add(identity);
            }
            if (allowed)
                Logger.Gateway("PrivacyGate: cloud send approved (rememberSession=" + remember + ")");
            return Tuple.Create(allowed, allowed && remember);
        }

        // Approval identity: provider + model + normalized endpoint +
        // dialect + account (key fingerprint, never the key). The old
        // provider-only identity carried a session approval across a
        // model switch (different data policy), a custom-endpoint
        // retarget, and an API-key/account rotation.
        internal static string ApprovalIdentity(IProviderAdapter provider,
            ProviderCredentials credentials)
        {
            string id = provider != null && provider.Info != null
                ? provider.Info.Id : "";
            var settings = SettingsManager.Instance.Settings;
            string model = credentials != null ? credentials.Model : null;
            if (string.IsNullOrWhiteSpace(model) && settings.Models != null)
                settings.Models.TryGetValue(id, out model);
            string endpoint = credentials != null ? credentials.BaseUrl : null;
            string apiType = credentials != null ? credentials.ApiType : null;
            if (id == "custom" || id == "agentrouter")
            {
                var config = settings.EndpointConfig(id);
                if (string.IsNullOrWhiteSpace(endpoint) && config != null)
                    endpoint = config.BaseUrl;
                if (string.IsNullOrWhiteSpace(apiType) && config != null)
                    apiType = config.ApiType;
            }
            string key = credentials != null ? credentials.ApiKey : null;
            if (string.IsNullOrEmpty(key))
            {
                try { key = SettingsManager.Instance.GetApiKey(id); }
                catch { key = null; }
            }
            return id + "|" + (model ?? "").Trim() + "|" +
                   NormalizeEndpoint(endpoint) + "|" +
                   (apiType ?? "").Trim().ToLowerInvariant() + "|" +
                   KeyFingerprint(key);
        }

        private static string NormalizeEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return "";
            Uri uri;
            if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out uri))
                return endpoint.Trim().TrimEnd('/').ToLowerInvariant();
            // Scheme/host/port/path only: userinfo and query (which
            // can carry secrets) never enter the identity.
            return uri.Scheme.ToLowerInvariant() + "://" +
                   uri.Host.ToLowerInvariant() +
                   (uri.IsDefaultPort ? "" : ":" + uri.Port) +
                   uri.AbsolutePath.TrimEnd('/');
        }

        private static string KeyFingerprint(string key)
        {
            if (string.IsNullOrEmpty(key)) return "nokey";
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(
                    System.Text.Encoding.UTF8.GetBytes(key.Trim()));
                var sb = new System.Text.StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

    }

    public sealed class ProviderRouter
    {
        private readonly ProviderRegistry _registry;
        private readonly ProviderHealthTracker _health;

        public ProviderRouter(ProviderRegistry registry)
            : this(registry, null)
        {
        }

        public ProviderRouter(ProviderRegistry registry, ProviderHealthTracker health)
        {
            if (registry == null) throw new ArgumentNullException("registry");
            _registry = registry;
            _health = health;
        }

        public async Task ProbeLocalProvidersAsync()
        {
            // Speed lane: probe both local providers in parallel;
            // sequential 2 s caps made worst-case availability
            // detection 4 s after pane open.
            var locals = _registry.All.Where(x =>
                string.Equals(x.Info.Id, "ollama", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Info.Id, "lmstudio", StringComparison.OrdinalIgnoreCase)).ToList();
            await Task.WhenAll(locals.Select(p => ProbeLocalProviderAsync(p)))
                .ConfigureAwait(false);
        }

        // Fresh adapter for probe/vision checks: Configure mutates
        // adapter state, and the registry instance may be the pinned
        // adapter of a running chat request — reconfiguring it from
        // a background probe swapped model/endpoint mid-request.
        private static IProviderAdapter FreshAdapter(string providerId)
        {
            try { return new ProviderRegistry().Get(providerId); }
            catch { return null; }
        }

        private async Task ProbeLocalProviderAsync(IProviderAdapter p)
        {
            // One catalog request serves hint + availability.
            var sw = Stopwatch.StartNew();
            RuntimeDiagnosticJournal.Event("local_probe", null, "start",
                null, null, "provider=" + p.Info.Id);
            bool ok = false;
            try
            {
                    var creds = BuildCredentials(p.Info.Id);
                    p = FreshAdapter(p.Info.Id) ?? p;
                    p.Configure(creds);
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    {
                        // ONE catalog request in the 2s deadline, on
                        // the fresh adapter; hint from same reply.
                        var models = await p.ListModelsAsync(cts.Token).ConfigureAwait(false);
                        _registry.SetLocalModelHint(p.Info.Id,
                            models != null && models.Count > 0 ? models[0] : null);
                        ok = models != null && models.Count > 0;
                        _registry.SetLocalAvailability(p.Info.Id, ok);
                        if (_health != null)
                        {
                            // Record under the selected local model
                            // key routing checks; provider-only state
                            // never gated the selected model.
                            string localModel = LocalModel(p.Info.Id);
                            if (ok) _health.RecordSuccess(p.Info.Id, localModel, sw.ElapsedMilliseconds);
                            else _health.RecordFailure(p.Info.Id, localModel, ErrorCode.PROVIDER_ERROR);
                        }
                    }
                    RuntimeDiagnosticJournal.Event("local_probe", null,
                        ok ? "available" : "no_models",
                        sw.ElapsedMilliseconds, null,
                        "provider=" + p.Info.Id +
                        "; models=" + (ok ? 1 : 0));
                }
                catch (OperationCanceledException)
                {
                    // Failed refresh clears stale hint (net0137).
                    _registry.SetLocalModelHint(p.Info.Id, null);
                    _registry.SetLocalAvailability(p.Info.Id, false);
                    if (_health != null) _health.RecordFailure(p.Info.Id, LocalModel(p.Info.Id), ErrorCode.TIMEOUT);
                }
                catch
                {
                    _registry.SetLocalModelHint(p.Info.Id, null);
                    _registry.SetLocalAvailability(p.Info.Id, false);
                    if (_health != null) _health.RecordFailure(p.Info.Id, LocalModel(p.Info.Id), ErrorCode.NETWORK_ERROR);
                }
            }

        public IProviderAdapter Resolve(string selectedProviderId, bool needsVision)
        {
            var settings = SettingsManager.Instance.Settings;

            if (settings.Privacy == PrivacyMode.LocalOnly)
            {
                var selectedCustomLocal = ResolveSelectedLoopbackEndpoint(selectedProviderId, needsVision);
                if (selectedCustomLocal != null) return selectedCustomLocal;

                // No silent substitution: LocalOnly with a cloud (or
                // unavailable local) selection must not quietly run a
                // DIFFERENT local provider/model than the user picked
                // (no automatic model switching). Only the selected
                // local provider itself may serve the request.
                var selectedLocal = _registry.Get(selectedProviderId);
                if (selectedLocal != null &&
                    selectedLocal.Info.Kind == ProviderKind.Local &&
                    IsCompatibleAvailableLocal(selectedLocal, needsVision))
                    return selectedLocal;

                if (needsVision && AnyLocalAvailable())
                {
                    throw new OmnixException(ErrorCode.MODEL_ERROR,
                        "Privacy Mode is Local Only, but no available local model is currently Vision-capable.",
                        "ProviderRouter.Resolve: local providers are reachable, needsVision=true, none reports vision support.",
                        "Load a multimodal local model in Ollama/LM Studio, test a Vision-capable loopback Custom endpoint, or use text-only context.");
                }

                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    Localization.Strings.T("S.Privacy.LocalOnlyBlocked").Replace("{0}",
                        string.IsNullOrWhiteSpace(selectedProviderId)
                            ? "cloud" : selectedProviderId),
                    "PrivacyMode=LocalOnly and no compatible local AI is reachable.",
                    "Start Ollama or LM Studio, configure a localhost Custom endpoint, or switch Privacy Mode in Settings.");
            }

            if (settings.PreferLocalWhenAvailable)
            {
                var local = ResolveAvailableLocal(settings.PreferredLocalProviderId, needsVision);
                if (local != null)
                {
                    Logger.Gateway("ProviderRouter: using available local provider '" + local.Info.Id +
                                   "' because PreferLocalWhenAvailable=true (needsVision=" + needsVision + ").");
                    return local;
                }
            }

            var chosen = _registry.Get(selectedProviderId);
            if (chosen == null)
                throw new OmnixException(ErrorCode.MODEL_ERROR,
                    "Provider '" + selectedProviderId + "' is not registered.",
                    "ProviderRouter.Resolve", "Pick a provider in Settings.");
            return chosen;
        }

        private IProviderAdapter ResolveSelectedLoopbackEndpoint(string selectedProviderId, bool needsVision)
        {
            // Both endpoint-config providers: a loopback AgentRouter
            // endpoint is Local after Configure exactly like Custom,
            // but LocalOnly resolution only special-cased Custom, so
            // the selected loopback AgentRouter was ignored in favour
            // of another local provider or blocked outright.
            string id = string.Equals(selectedProviderId, "custom",
                    StringComparison.OrdinalIgnoreCase) ? "custom"
                : string.Equals(selectedProviderId, "agentrouter",
                    StringComparison.OrdinalIgnoreCase) ? "agentrouter"
                : null;
            if (id == null) return null;

            var settings = SettingsManager.Instance.Settings;
            var cp = settings.EndpointConfig(id);
            if (cp == null || string.IsNullOrWhiteSpace(cp.BaseUrl)) return null;

            Uri uri;
            // Same loopback definition as EndpointPolicy.Classify
            // (custom adapter/diagnostics already treat *.localhost
            // and 127.0.0.2 as local): LocalOnly chat rejected a
            // selected models.localhost endpoint Detect/Test had
            // accepted as local, or silently fell back elsewhere.
            if (!Uri.TryCreate(cp.BaseUrl, UriKind.Absolute, out uri) ||
                Security.EndpointPolicy.Classify(uri.Host) !=
                    Security.EndpointClass.Loopback)
                return null;

            // Gateway records endpoint-provider failures under
            // HostKey(id, baseUrl)+model; the bare provider bucket
            // is never written, so this gate was dead code.
            string loopbackModel = LocalModel(id) ??
                (cp != null ? cp.Model : null);
            if (_health != null && _health.IsCircuitOpen(
                    ProviderHealthTracker.HostKey(id, cp.BaseUrl),
                    loopbackModel))
                return null;

            var custom = _registry.Get(id);
            if (custom == null) return null;
            custom.Configure(BuildCredentials(id));

            if (needsVision && !custom.SupportsVisionNow())
                throw new OmnixException(ErrorCode.MODEL_ERROR,
                    "The selected localhost Custom provider has not been verified as Vision-capable.",
                    "ProviderRouter.Resolve: loopback endpoint selected; needsVision=true; SupportsVisionNow=false.",
                    "Choose a multimodal local model in Settings (Detect models, then Test model(s)), or send text-only context.");

            Logger.Gateway("ProviderRouter: LocalOnly accepted selected loopback endpoint.");
            return custom;
        }

        private IProviderAdapter ResolveAvailableLocal(string preferredId, bool needsVision)
        {
            var candidates = _registry.All
                .Where(x => x.Info.Kind == ProviderKind.Local)
                .Where(x => IsCompatibleAvailableLocal(x, needsVision))
                .OrderBy(x => string.Equals(x.Info.Id, preferredId, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(x => _health != null
                    ? Math.Max(_health.GetRoutingPenalty(x.Info.Id, LocalModel(x.Info.Id)),
                               _health.GetRoutingPenalty(x.Info.Id))
                    : 0)
                .ThenBy(x => x.Info.DisplayName ?? x.Info.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return candidates.FirstOrDefault();
        }

        private bool IsCompatibleAvailableLocal(IProviderAdapter provider, bool needsVision)
        {
            if (provider == null || provider.Info.Kind != ProviderKind.Local) return false;
            if (!_registry.IsLocalAvailable(provider.Info.Id)) return false;
            // A running local server with no model selected in
            // OMNIX is not a usable route: resolving to it hijacked
            // a valid selected cloud request (PreferLocal) or
            // failed naming a provider the user never selected
            // (LocalOnly), instead of falling through / privacy
            // block. The detected hint is display-only.
            if (string.IsNullOrWhiteSpace(LocalModel(provider.Info.Id)))
                return false;
            if (_health != null &&
                (_health.IsCircuitOpen(provider.Info.Id, LocalModel(provider.Info.Id)) ||
                 _health.IsCircuitOpen(provider.Info.Id))) return false;
            if (!needsVision) return true;

            try
            {
                var fresh = FreshAdapter(provider.Info.Id) ?? provider;
                fresh.Configure(BuildCredentials(provider.Info.Id));
                return fresh.SupportsVisionNow();
            }
            catch
            {
                return false;
            }
        }

        private string LocalModel(string providerId)
        {
            try
            {
                string model;
                var models = SettingsManager.Instance.Settings.Models;
                if (models != null && models.TryGetValue(providerId, out model) &&
                    !string.IsNullOrWhiteSpace(model))
                    return model;
            }
            catch { }
            return null; // detected hint is display-only, never a selection
        }

        private bool AnyLocalAvailable()
        {
            foreach (var p in _registry.All.Where(x => x.Info.Kind == ProviderKind.Local))
                if (_registry.IsLocalAvailable(p.Info.Id)) return true;
            return false;
        }

        /// <summary>Fresh adapter instance for one request: registry
        /// adapters are shared and Configure mutates model/key/client,
        /// so concurrent panes (or a local probe) could reconfigure a
        /// request mid-flight.</summary>
        public IProviderAdapter FreshInstance(string providerId)
        {
            var registered = _registry.Get(providerId);
            var fresh = new ProviderRegistry().Get(providerId);
            // A registry whose adapter for this id is NOT the built-in
            // type was deliberately composed that way (fixture/test
            // registries, embedders): silently swapping in the real
            // network adapter discarded the resolved provider and
            // sent the request to the real endpoint instead. Only
            // the built-in adapter gets a fresh instance; a composed
            // adapter is used exactly as resolved.
            if (registered != null && fresh != null &&
                registered.GetType() != fresh.GetType())
                return registered;
            return fresh ?? registered;
        }

        public ProviderCredentials BuildCredentials(string providerId)
        {
            // Canonical id: " Groq " resolved in the registry but
            // the switch below missed it and built keyless creds.
            providerId = (providerId ?? "").Trim().ToLowerInvariant();
            var settings = SettingsManager.Instance.Settings;
            var creds = new ProviderCredentials();

            string model;
            creds.Model = settings.Models != null && settings.Models.TryGetValue(providerId, out model) ? model : null;

            switch (providerId)
            {
                case "gemini":
                case "groq":
                case "openrouter":
                case "mistral":
                case "huggingface":
                case "cerebras":
                case "sambanova":
                case "siliconflow":
                case "nvidia":
                case "kilo":
                case "zai":
                case "cohere":
                case "qwen":
                    creds.ApiKey = SettingsManager.Instance.GetApiKey(providerId);
                    break;
                case "cloudflare":
                    string account = (settings.CloudflareAccountId ?? "").Trim();
                    if (!System.Text.RegularExpressions.Regex.IsMatch(account, "^[a-fA-F0-9]{32}$"))
                        throw OmnixException.Model("Enter your Cloudflare account ID (32 hexadecimal characters).");
                    creds.BaseUrl = "https://api.cloudflare.com/client/v4/accounts/" + account + "/ai/v1";
                    creds.ApiKey = SettingsManager.Instance.GetApiKey(providerId);
                    break;
                case "ollama":
                    creds.BaseUrl = "http://localhost:11434";
                    break;
                case "lmstudio":
                    creds.BaseUrl = "http://localhost:1234/v1";
                    break;
                case "custom":
                case "agentrouter":
                    var cp = settings.EndpointConfig(providerId);
                    creds.BaseUrl = cp != null ? cp.BaseUrl : null;
                    creds.ApiType = cp != null ? cp.ApiType : null;
                    if (string.IsNullOrWhiteSpace(creds.Model))
                        creds.Model = cp != null ? cp.Model : null;
                    creds.ApiKey = SettingsManager.Instance.GetApiKey(providerId);
                    break;
            }
            return creds;
        }
}
}
