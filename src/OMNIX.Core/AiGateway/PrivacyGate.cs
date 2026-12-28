using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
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
        private int _sessionGeneration;

        /// <summary>Consent epoch: incremented on every session reset
        /// (privacy change, document change). The gateway's per-request
        /// approval cache keys on it, so tightening privacy and then
        /// restoring it mid-request cannot resurrect a cached approval
        /// whose session consent was revoked in between.</summary>
        public int SessionEpoch
        {
            get { return System.Threading.Volatile.Read(ref _sessionGeneration); }
        }

        public void ResetSession()
        {
            lock (_sessionApproved)
            {
                _sessionApproved.Clear();
                // A confirmation dialog already open belongs to the
                // pre-reset session: its remember must not resurrect
                // an approval the reset (document/privacy change in
                // another pane) just revoked.
                _sessionGeneration++;
            }
        }

        // Kind is mutable adapter state for endpoint-configured
        // providers (derived at last Configure): a stale Local after
        // the endpoint was changed to a cloud host must not skip
        // confirmation/LocalOnly. Re-verify the destination that
        // will actually be sent to is loopback NOW.
        private static bool IsVerifiedLocal(IProviderAdapter provider,
            string pinnedBaseUrl)
        {
            if (provider.Info.Kind != ProviderKind.Local) return false;
            string id = provider.Info.Id;
            if (!string.Equals(id, "custom", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(id, "agentrouter", StringComparison.OrdinalIgnoreCase))
                return true;
            string baseUrl = pinnedBaseUrl;
            if (baseUrl == null)
            {
                var endpoint = SettingsManager.Instance.Settings
                    .EndpointConfig(id);
                baseUrl = endpoint != null ? endpoint.BaseUrl : null;
            }
            Uri uri;
            return baseUrl != null &&
                   Uri.TryCreate(baseUrl, UriKind.Absolute, out uri) &&
                   EndpointPolicy.Classify(uri.Host) ==
                       EndpointClass.Loopback;
        }

        // pinnedBaseUrl: the destination this request will actually
        // send to (credentials pinned at request start). Consent
        // identity/label must describe THAT destination, not live
        // Settings, which another pane/host may have changed since
        // pinning — otherwise the prompt names one host while the
        // document goes to another.
        private static string IdentityFor(IProviderAdapter provider,
            string pinnedBaseUrl = null)
        {
            string identity = provider.Info.Id;
            if (identity == "custom" || identity == "agentrouter" ||
                identity == "cloudflare")
            {
                if (pinnedBaseUrl != null)
                {
                    identity += "|" + pinnedBaseUrl;
                    return identity;
                }
                if (identity == "cloudflare")
                {
                    // Cloudflare destination is per-account (account
                    // id in the URL path): a remembered approval must
                    // not carry over to a different account typed
                    // later in Settings.
                    identity += "|" + (SettingsManager.Instance.Settings
                        .CloudflareAccountId ?? "");
                    return identity;
                }
                var endpoint = SettingsManager.Instance.Settings.EndpointConfig(provider.Info.Id);
                identity += "|" + (endpoint != null ? endpoint.BaseUrl : "");
            }
            return identity;
        }

        /// <summary>True only when this exact provider identity was
        /// approved for the session (AskBeforeSending + remember).
        /// Used by the image-send probe so captures follow the same
        /// approval as the request itself.</summary>
        /// <summary>What the user actually approves: provider name plus,
        /// for endpoint-configured providers, the destination host (a
        /// bare "Custom Provider" label is identical for any host, so
        /// consent was uninformed after an endpoint change).</summary>
        private static string DestinationLabel(IProviderAdapter provider,
            string pinnedBaseUrl = null)
        {
            string label = provider.Info.DisplayName ?? provider.Info.Id;
            if (provider.Info.Id == "custom" ||
                provider.Info.Id == "agentrouter")
            {
                var endpoint = SettingsManager.Instance.Settings
                    .EndpointConfig(provider.Info.Id);
                string baseUrl = pinnedBaseUrl ??
                    (endpoint != null ? endpoint.BaseUrl : null);
                Uri uri;
                if (baseUrl != null &&
                    Uri.TryCreate(baseUrl, UriKind.Absolute, out uri) &&
                    !string.IsNullOrEmpty(uri.Host))
                    // Scheme+port too: http://host:1234 and
                    // https://host:9999 are different destinations
                    // (identity re-asks) and the prompt must say so.
                    // Path too: two tenants/paths on one host are
                    // different destinations (identity re-asks) and
                    // scheme://host:port alone made consent blind
                    // to which one. Query/opaque segments masked.
                    label += " (" + uri.Scheme + "://" + uri.Host +
                             ":" + uri.Port +
                             ProviderProtocol.DestinationPathLabel(baseUrl) +
                             ")";
            }
            if (provider.Info.Id == "cloudflare")
            {
                // Per-account destination: show which account (last 4
                // only) so a changed account is visible in the prompt.
                // Pinned URL carries the account actually sent to.
                string account = (SettingsManager.Instance.Settings
                    .CloudflareAccountId ?? "").Trim();
                if (pinnedBaseUrl != null)
                {
                    int at = pinnedBaseUrl.IndexOf("/accounts/",
                        StringComparison.OrdinalIgnoreCase);
                    if (at >= 0)
                    {
                        string rest = pinnedBaseUrl.Substring(at + 10);
                        int slash = rest.IndexOf('/');
                        account = slash >= 0
                            ? rest.Substring(0, slash) : rest;
                    }
                }
                if (account.Length >= 4)
                    label += " (account …" +
                             account.Substring(account.Length - 4) + ")";
            }
            return label;
        }

        public bool IsSessionApproved(IProviderAdapter provider,
            string pinnedBaseUrl = null)
        {
            if (provider == null || provider.Info == null) return false;
            if (IsVerifiedLocal(provider, pinnedBaseUrl)) return true;
            lock (_sessionApproved)
                return _sessionApproved.Contains(
                    IdentityFor(provider, pinnedBaseUrl));
        }

        /// <returns>True when the approval may be cached for the
        /// rest of the request (local, CloudAllowed, session-
        /// remembered). False for Allow-once: that approval covers
        /// THIS send only — the next agent round carries new tool
        /// results/document data and must ask again.</returns>
        public async Task<bool> EnsureAllowedAsync(IProviderAdapter provider,
            string pinnedBaseUrl = null,
            CancellationToken ct = default(CancellationToken),
            string approvalIdentity = null)
        {
            // Fail closed: no provider identity means no privacy
            // verdict is possible, so nothing may be sent.
            if (provider == null || provider.Info == null)
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    "No provider is selected, so this request was not sent.",
                    "PrivacyGate: provider or provider info is null.",
                    "Check the selected provider in Settings, then try again.");
            if (IsVerifiedLocal(provider, pinnedBaseUrl)) return true;

            PrivacyMode mode = SettingsManager.Instance.Settings.Privacy;
            if (mode == PrivacyMode.CloudAllowed) return true;

            if (mode == PrivacyMode.LocalOnly)
            {
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    Localization.Strings.T("S.Privacy.LocalOnlyBlocked").Replace("{0}", provider.Info.DisplayName),
                    "PrivacyMode=LocalOnly; requested provider=" + provider.Info.Id,
                    "The selected provider stays selected and nothing was sent. Check Privacy Mode in Settings.");
            }

            string computedIdentity = IdentityFor(provider, pinnedBaseUrl);
            string identity = string.IsNullOrEmpty(approvalIdentity)
                ? computedIdentity : approvalIdentity;
            lock (_sessionApproved)
            {
                if (_sessionApproved.Contains(identity) ||
                    _sessionApproved.Contains(computedIdentity))
                    return true;
            }

            if (CloudConfirmationCallback == null)
            {
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    "Cloud send requires confirmation but no confirmation handler is wired.",
                    "PrivacyGate", "Select Privacy Mode 'Cloud Allowed' or restart the panel.");
            }

            int epochAtDialog;
            lock (_sessionApproved)
                epochAtDialog = _sessionGeneration;
            var outcome = await CloudConfirmationCallback(
                DestinationLabel(provider, pinnedBaseUrl), ct).ConfigureAwait(true);
            // recheck after confirmation: the dialog may have stayed
            // open while another host/pane tightened privacy or
            // changed the destination: approval of the OLD state
            // must not send under the new one.
            PrivacyMode privacyAfterCallback =
                SettingsManager.Instance.Settings.Privacy;
            if (privacyAfterCallback == PrivacyMode.LocalOnly ||
                (mode == PrivacyMode.CloudAllowed &&
                 privacyAfterCallback != PrivacyMode.CloudAllowed) ||
                IdentityFor(provider, pinnedBaseUrl) != computedIdentity)
            {
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    "Privacy settings changed while confirmation was open, so this request was not sent.",
                    "PrivacyGate: settings changed during confirmation.",
                    "Nothing was sent. Send again to review the current destination.");
            }
            bool allowed = outcome != null && outcome.Item1;
            bool remember = outcome != null && outcome.Item2;
            if (!allowed)
            {
                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    "You declined sending this request to " + provider.Info.DisplayName + ".",
                    "PrivacyMode=AskBeforeSending; user declined.",
                    "Nothing was sent. Check Privacy Mode in Settings if this was not intended.");
            }
            if (remember)
            {
                lock (_sessionApproved)
                {
                    // Reset during the dialog revoked session
                    // approvals; this one send was just approved by
                    // the user, but remembering it would undo the
                    // reset for every later send.
                    if (_sessionGeneration == epochAtDialog)
                    {
                        _sessionApproved.Add(identity);
                        _sessionApproved.Add(computedIdentity);
                    }
                }
            }
            Logger.Gateway("PrivacyGate: cloud send approved (rememberSession=" + remember + ")");
            // Allow-once (Item2 false) is not cacheable for
            // later rounds of this request.
            return outcome.Item2;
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

        // Probes use CreateRequestInstance (below): Configure mutates
        // adapter state, and the registry instance may be the pinned
        // adapter of a running chat request — reconfiguring it from
        // a background probe swapped model/endpoint mid-request,
        // while a brand-new registry lost the composed adapter.

        private async Task ProbeLocalProviderAsync(IProviderAdapter provider)
        {
            var sw = Stopwatch.StartNew();
            RuntimeDiagnosticJournal.Event("local_probe", null, "start",
                null, null, "provider=" + provider.Info.Id);
            bool ok = false;
            try
            {
                    // One catalog request on a fresh instance serves
                    // hint + availability inside the 2s budget.
                    var p = _registry.CreateRequestInstance(provider.Info.Id) ?? provider;
                    var creds = BuildCredentials(provider.Info.Id);
                    p.Configure(creds);
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                    {
                        var models = await p.ListModelsAsync(cts.Token).ConfigureAwait(false);
                        ok = models != null && models.Count > 0;
                        if (ok) _registry.SetLocalModelHint(p.Info.Id, models[0]);
                        else _registry.SetLocalModelHint(p.Info.Id, null);
                        _registry.SetLocalAvailability(provider.Info.Id, ok);
                        if (_health != null)
                        {
                            // Model-keyed, matching the state the
                            // gateway consults: model-less probe state
                            // never opened/cleared the real circuit.
                            if (ok) _health.RecordSuccess(p.Info.Id, LocalModel(p.Info.Id), sw.ElapsedMilliseconds);
                            else _health.RecordFailure(p.Info.Id, LocalModel(p.Info.Id), ErrorCode.PROVIDER_ERROR);
                        }
                    }
                    RuntimeDiagnosticJournal.Event("local_probe", null,
                        ok ? "available" : "no_models",
                        sw.ElapsedMilliseconds, null,
                        "provider=" + provider.Info.Id +
                        "; models=" + (ok ? 1 : 0));
                }
                catch (OperationCanceledException)
                {
                    // Failed refresh clears stale hint (net0137).
                    _registry.SetLocalModelHint(provider.Info.Id, null);
                    _registry.SetLocalAvailability(provider.Info.Id, false);
                    if (_health != null) _health.RecordFailure(provider.Info.Id, LocalModel(provider.Info.Id), ErrorCode.TIMEOUT);
                }
                catch
                {
                    _registry.SetLocalModelHint(provider.Info.Id, null);
                    _registry.SetLocalAvailability(provider.Info.Id, false);
                    if (_health != null) _health.RecordFailure(provider.Info.Id, LocalModel(provider.Info.Id), ErrorCode.NETWORK_ERROR);
                }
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

        public IProviderAdapter Resolve(string selectedProviderId, bool needsVision)
        {
            var settings = SettingsManager.Instance.Settings;

            if (settings.Privacy == PrivacyMode.LocalOnly)
            {
                // The selected provider stays selected: LocalOnly
                // blocks a cloud selection, it never silently
                // substitutes a different (local) provider/model.
                var selectedCustomLocal = ResolveSelectedLoopbackEndpoint(selectedProviderId, needsVision);
                if (selectedCustomLocal != null) return selectedCustomLocal;

                var selected = _registry.Get(selectedProviderId);
                // Endpoint-configured providers resolve as local ONLY
                // via the loopback-verified path above: their Kind is
                // derived from the last Configure, so a stale Local
                // (previous loopback endpoint, now changed to cloud
                // in Settings) must not pass this generic branch.
                if (selected != null &&
                    !IsEndpointConfigured(selected.Info.Id) &&
                    selected.Info.Kind == ProviderKind.Local)
                {
                    if (needsVision)
                    {
                        selected.Configure(BuildCredentials(selected.Info.Id));
                        if (!selected.SupportsVisionNow())
                            throw new OmnixException(ErrorCode.MODEL_ERROR,
                                "Privacy Mode is Local Only and the selected local model is not Vision-capable.",
                                "ProviderRouter.Resolve: selected local provider, needsVision=true, SupportsVisionNow=false.",
                                "Send text-only context, or load a multimodal model in the selected local provider and test it in Settings.");
                    }
                    return selected;
                }

                throw new OmnixException(ErrorCode.PRIVACY_BLOCKED,
                    Localization.Strings.T("S.Privacy.LocalOnlyBlocked").Replace("{0}",
                        string.IsNullOrWhiteSpace(selectedProviderId)
                            ? "cloud" : selectedProviderId),
                    "PrivacyMode=LocalOnly; selected provider is not local; nothing was sent and no substitute was used.",
                    "The selected provider stays selected. Check Privacy Mode in Settings.");
            }

            // PreferLocalWhenAvailable must never substitute a different
            // provider/model for the selected one (selected stays, no
            // silent fallback): it only confirms an already-selected
            // local provider. A cloud selection is honoured as-is.
            if (settings.PreferLocalWhenAvailable)
            {
                var provider = _registry.Get(selectedProviderId);
                if (provider != null &&
                    provider.Info.Kind == ProviderKind.Local &&
                    !string.IsNullOrWhiteSpace(LocalModel(provider.Info.Id)))
                {
                    var selectedLocal = provider;
                    return selectedLocal;
                }
            }

            var chosen = _registry.Get(selectedProviderId);
            if (chosen == null)
                throw new OmnixException(ErrorCode.MODEL_ERROR,
                    "Provider '" + selectedProviderId + "' is not registered.",
                    "ProviderRouter.Resolve", "Pick a provider in Settings.");
            return chosen;
        }

        private static bool IsEndpointConfigured(string providerId)
        {
            return string.Equals(providerId, "custom",
                       StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(providerId, "agentrouter",
                       StringComparison.OrdinalIgnoreCase);
        }

        private IProviderAdapter ResolveSelectedLoopbackEndpoint(string selectedProviderId, bool needsVision)
        {
            // Both endpoint-configured providers: a loopback
            // AgentRouter is as local as a loopback Custom, and the
            // verdict comes from classifying the configured endpoint
            // NOW, never from the adapter's mutable Kind (stale after
            // an endpoint change, unset before first Configure).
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
                EndpointPolicy.Classify(uri.Host) != EndpointClass.Loopback)
                return null;

            if (_health != null &&
                _health.IsCircuitOpen(ProviderHealthTracker.HostKey(id, cp.BaseUrl)))
                return null;

            var custom = _registry.Get(id);
            if (custom == null) return null;
            custom.Configure(BuildCredentials(id));

            if (needsVision && !custom.SupportsVisionNow())
                throw new OmnixException(ErrorCode.MODEL_ERROR,
                    "The selected localhost endpoint provider has not been verified as Vision-capable.",
                    "ProviderRouter.Resolve: loopback endpoint selected; needsVision=true; SupportsVisionNow=false.",
                    "Send text-only context, or load a multimodal model for the selected endpoint and test it in Settings (Detect models, then Test model(s)).");

            Logger.Gateway("ProviderRouter: LocalOnly accepted selected loopback endpoint provider.");
            return custom;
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
                default:
                    // A deliberately composed registry (fixture /
                    // embedder adapter, the same composition
                    // CreateRequestInstance and FreshInstance
                    // preserve) carries its own endpoint/key
                    // handling in the adapter: hand it the selected
                    // model and no invented key/URL. Resolve already
                    // refused ids the registry does not hold.
                    if (_registry.Get(providerId) != null)
                        break;
                    // Never hand back empty credentials silently: an
                    // unknown id is a settings/registry error and the
                    // caller must hear about it, not send keyless.
                    throw OmnixException.Model(
                        "Provider '" + providerId + "' is not a known provider. Check the selected provider in Settings.");
            }
            return creds;
        }
}
}
