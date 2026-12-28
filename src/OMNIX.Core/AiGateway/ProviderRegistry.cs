using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Adapters;

namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Provider registry. Provider-owned setup URLs, access/cost hints and maintained default
    /// model ids are centralized here. Cloud free-tier metadata is informational: OMNIX still
    /// loads live model lists and surfaces provider quota/rate-limit errors instead of promising
    /// that a cloud provider will remain free forever. Every cloud access classification carries
    /// an official verification source and date so stale claims remain visible to the user.
    /// </summary>
    public sealed class ProviderRegistry
    {
        private const string AccessVerifiedDate = ProviderPresets.VerifiedDate;

        private readonly List<IProviderAdapter> _providers;
        private readonly Dictionary<string, bool> _localAvailability;
        private readonly Dictionary<string, string> _localModelHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public ProviderRegistry()
        {
            // Free-first order (Settings keeps Custom first and local last): keyless /
            // no-card generous tiers, then free tiers, then card-gated trials and
            // paid relabels. Gemini is not offered in Afghanistan and NVIDIA phone
            // verification excludes Afghan numbers, so neither leads the list.
            _providers = new List<IProviderAdapter>();
            _providers.Add(new CompatiblePresetAdapter(ProviderPresets.Get("kilo")));
            _providers.Add(new CompatiblePresetAdapter(ProviderPresets.Get("zai")));
            _providers.Add(new GroqAdapter());
            _providers.Add(new OpenRouterAdapter());
            _providers.Add(new CloudflareAdapter());
            _providers.Add(new CompatiblePresetAdapter(ProviderPresets.Get("cohere")));
            _providers.Add(new CompatiblePresetAdapter(ProviderPresets.Get("qwen")));
            _providers.Add(new CompatiblePresetAdapter(ProviderPresets.Get("sambanova")));
            _providers.Add(new GeminiAdapter());
            _providers.Add(new CompatiblePresetAdapter(ProviderPresets.Get("nvidia")));
            _providers.Add(new CompatiblePresetAdapter(ProviderPresets.Get("siliconflow")));
            _providers.Add(new CerebrasAdapter());
            _providers.Add(new MistralAdapter());
            _providers.Add(new HuggingFaceAdapter());
            _providers.Add(new CustomOpenAiCompatibleAdapter());
            _providers.Add(new CustomOpenAiCompatibleAdapter("agentrouter"));
            _providers.Add(new OllamaAdapter());
            _providers.Add(new LmStudioAdapter());
            _localAvailability = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            ApplyOfficialMetadata();
            foreach (var provider in _providers)
            {
                string name;
                if (DisplayNames.TryGetValue(provider.Info.Id, out name))
                    provider.Info.DisplayName = name;
            }
        }

        private static readonly Dictionary<string, string> DisplayNames = new Dictionary<string, string>
        {
            { "kilo", "Kilo Gateway" }, { "zai", "Z.ai (GLM)" }, { "cohere", "Cohere" },
            { "qwen", "Qwen (Alibaba)" }, { "cloudflare", "Cloudflare" },
            { "siliconflow", "SiliconFlow" }, { "custom", "Custom Provider" },
            { "agentrouter", "Agent Router" }, { "sambanova", "SambaNova" },
            { "nvidia", "NVIDIA" }, { "gemini", "Gemini" }, { "groq", "Groq" },
            { "openrouter", "OpenRouter" }, { "mistral", "Mistral" },
            { "huggingface", "Hugging Face" }, { "cerebras", "Cerebras" },
            { "ollama", "Ollama" }, { "lmstudio", "LM Studio" }
        };

        private void ApplyOfficialMetadata()
        {
            // Compatible presets (kilo/zai/cohere/qwen/sambanova/nvidia/siliconflow)
            // carry their metadata in ProviderPresets; the adapters below are the
            // dedicated ones. All access claims re-checked 2026-12-19; see
            // docs/PROVIDER_MATRIX.md for limits, card and geo evidence.
            SetMetadata("cloudflare", "https://developers.cloudflare.com/workers-ai/",
                "https://dash.cloudflare.com/",
                "@cf/openai/gpt-oss-120b",
                ProviderAccessProfile.FreeTierAvailable,
                "10,000 Neurons/day free on the Workers Free plan (resets 00:00 UTC); requests fail past the cap instead of billing. Some newer models are Workers Paid only. Account ID and API token required, no card for the free plan.",
                "https://developers.cloudflare.com/workers-ai/platform/pricing/", AccessVerifiedDate);
            SetMetadata("gemini",
                "https://ai.google.dev/gemini-api/docs",
                "https://aistudio.google.com/apikey",
                "gemini-3.8-flash",
                ProviderAccessProfile.FreeTierAvailable,
                "Free tier, no card, but NOT available in Afghanistan (Google's region list) and free-tier content may be used to improve Google products. Main Flash models allow only about 20 requests/day; Flash-Lite (about 500/day) and Gemma 4 (14,400/day) last far longer for agent work. Exact limits are shown per project in AI Studio.",
                "https://ai.google.dev/gemini-api/docs/pricing",
                AccessVerifiedDate);

            SetMetadata("groq",
                "https://groq.com/",
                "https://console.groq.com/keys",
                "openai/gpt-oss-120b",
                ProviderAccessProfile.FreeTierAvailable,
                "Free plan, no payment method. Since Dec 2026 the chat models (gpt-oss-120b/20b, qwen3.8-27b) allow 10 requests/minute, 100/day and 200,000 tokens/day each. Llama models left the free plan.",
                "https://console.groq.com/docs/rate-limits",
                AccessVerifiedDate);

            SetMetadata("openrouter",
                "https://openrouter.ai/",
                "https://openrouter.ai/settings/keys",
                "openrouter/free",
                ProviderAccessProfile.FreeModelsAvailable,
                "Free models (openrouter/free and :free variants), no card: 20 requests/minute and 50 requests/day, or 1,000/day after buying $10 of credits once. Failed attempts count toward the daily cap.",
                "https://openrouter.ai/collections/free-models",
                AccessVerifiedDate);

            SetMetadata("mistral",
                "https://mistral.ai/",
                "https://console.mistral.ai/",
                "mistral-small-latest",
                ProviderAccessProfile.AccountDependent,
                "No free API anymore: since Nov 2026 Mistral Free mode excludes API access and free-mode keys fail with HTTP 402 until prepaid credits / pay-as-you-go are enabled. Kept for users with a paid Mistral account (cheap per-token prices).",
                "https://docs.mistral.ai/admin/billing-usage/subscriptions",
                AccessVerifiedDate);

            SetMetadata("huggingface",
                "https://huggingface.co/",
                "https://huggingface.co/settings/tokens",
                "openai/gpt-oss-120b:fastest",
                ProviderAccessProfile.AccountDependent,
                "No free inference credits anymore: since Nov 2026 free accounts must buy credits before Inference Providers will answer (PRO includes $2/month). Kept for users with Hugging Face credits; use OpenRouter/Kilo for free routing instead.",
                "https://huggingface.co/docs/inference-providers/pricing",
                AccessVerifiedDate);

            SetMetadata("cerebras",
                "https://www.cerebras.ai/",
                "https://cloud.cerebras.ai/",
                "gpt-oss-120b",
                ProviderAccessProfile.AccountDependent,
                "No permanent free tier: new accounts get a one-time $5 trial credit (30 days) only after adding a verified payment method. Trial gpt-oss-120b is capped at 5 requests/minute and 1M tokens/day.",
                "https://www.cerebras.ai/pricing",
                AccessVerifiedDate);

            SetMetadata("ollama",
                "https://ollama.com/",
                null,
                null,
                ProviderAccessProfile.LocalNoCost,
                "Runs locally on this PC. OMNIX does not charge or meter local inference; compute/storage use comes from the user's own machine.",
                "https://docs.ollama.com/",
                AccessVerifiedDate);

            SetMetadata("lmstudio",
                "https://lmstudio.ai/",
                null,
                null,
                ProviderAccessProfile.LocalNoCost,
                "Runs locally on this PC through the LM Studio local server. OMNIX does not meter local inference.",
                "https://lmstudio.ai/docs",
                AccessVerifiedDate);

            var custom = Get("custom");
            if (custom != null)
            {
                custom.Info.AccessProfile = ProviderAccessProfile.CustomEndpoint;
                custom.Info.AccessNotes = "Cost, privacy, authentication and limits are defined entirely by the user-configured endpoint.";
                custom.Info.AccessVerifiedUtc = null;
                custom.Info.AccessVerificationUrl = null;
            }

            var gemini = Get("gemini");
            if (gemini != null)
                gemini.Info.Notes = "Vision-capable Gemini provider. Not offered in Afghanistan; free-tier data may train Google models.";

            var groq = Get("groq");
            if (groq != null)
                groq.Info.Notes = "Very fast GroqCloud inference. Free plan limits are per model; see access notes.";

            var openRouter = Get("openrouter");
            if (openRouter != null)
                openRouter.Info.Notes = "Multi-provider router. openrouter/free and :free variants are listed before paid models.";
        }

        private void SetMetadata(
            string id,
            string website,
            string apiKey,
            string defaultModel,
            ProviderAccessProfile accessProfile,
            string accessNotes,
            string verificationUrl,
            string verifiedUtc)
        {
            var provider = Get(id);
            if (provider == null) return;
            provider.Info.OfficialWebsiteUrl = website;
            provider.Info.ApiKeyUrl = apiKey;
            provider.Info.AccessProfile = accessProfile;
            provider.Info.AccessNotes = accessNotes;
            provider.Info.AccessVerificationUrl = verificationUrl;
            provider.Info.AccessVerifiedUtc = verifiedUtc;
            // No preselection: metadata defaultModel is ignored at
            // runtime; only the user's selected model ever runs.
            provider.Info.DefaultModel = "";
        }

        // Read-only view: returning the live list let any caller cast
        // and mutate the registry for every other pane.
        public IReadOnlyList<IProviderAdapter> All
        { get { return _providers.AsReadOnly(); } }

        /// <summary>Fresh adapter instance for one request. The
        /// registry instances are shared by every pane/host and by
        /// Settings tests/probes: Configure on the shared instance,
        /// then a privacy dialog, then SendAsync capturing adapter
        /// state let another pane's Configure swap key/model/
        /// endpoint under an approval granted for the pinned
        /// destination. A per-request instance cannot be
        /// reconfigured by anyone else. Metadata is copied from
        /// the shared instance (Kind excluded for endpoint-
        /// configured providers: Configure derives it from the
        /// pinned endpoint, never from a stale shared snapshot).</summary>
        public IProviderAdapter CreateRequestInstance(string id)
        {
            var shared = Get(id);
            if (shared == null) return null;
            IProviderAdapter fresh;
            switch ((shared.Info.Id ?? "").ToLowerInvariant())
            {
                case "groq": fresh = new GroqAdapter(); break;
                case "openrouter": fresh = new OpenRouterAdapter(); break;
                case "cloudflare": fresh = new CloudflareAdapter(); break;
                case "gemini": fresh = new GeminiAdapter(); break;
                case "cerebras": fresh = new CerebrasAdapter(); break;
                case "mistral": fresh = new MistralAdapter(); break;
                case "huggingface": fresh = new HuggingFaceAdapter(); break;
                case "custom":
                case "agentrouter":
                    fresh = new CustomOpenAiCompatibleAdapter(shared.Info.Id);
                    break;
                case "ollama": fresh = new OllamaAdapter(); break;
                case "lmstudio": fresh = new LmStudioAdapter(); break;
                default:
                    var preset = ProviderPresets.Get(shared.Info.Id);
                    // Unknown id: only a composed registry can hold
                    // it (fixture/embedder) -- use it as resolved
                    // instead of dropping to null.
                    if (preset == null) return shared;
                    fresh = new CompatiblePresetAdapter(preset);
                    break;
            }
            // A registry whose adapter for this id is NOT the
            // built-in type was deliberately composed that way
            // (fixture/test registries, embedders): switching by
            // id alone swapped in the real network adapter and
            // sent harness requests to the real endpoint
            // (ResponsiveGatewayRegression network error, CI
            // head 56d8655). Same guard as
            // ProviderRouter.FreshInstance: only the built-in
            // adapter gets a fresh instance; a composed adapter
            // is used exactly as resolved.
            if (shared.GetType() != fresh.GetType()) return shared;
            var from = shared.Info;
            var to = fresh.Info;
            to.DisplayName = from.DisplayName;
            to.Vision = from.Vision;
            to.RequiresApiKey = from.RequiresApiKey;
            to.Notes = from.Notes;
            to.AccessProfile = from.AccessProfile;
            to.OfficialWebsiteUrl = from.OfficialWebsiteUrl;
            to.ApiKeyUrl = from.ApiKeyUrl;
            to.AccessVerificationUrl = from.AccessVerificationUrl;
            to.AccessVerifiedUtc = from.AccessVerifiedUtc;
            bool endpointConfigured =
                string.Equals(from.Id, "custom",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(from.Id, "agentrouter",
                    StringComparison.OrdinalIgnoreCase);
            if (!endpointConfigured)
            {
                to.Kind = from.Kind;
                to.AccessNotes = from.AccessNotes;
            }
            return fresh;
        }

        public IProviderAdapter Get(string id)
        {
            // Trim like ProviderPresets.Get: a stored/hand-edited
            // " groq " previously resolved to no provider at all.
            if (string.IsNullOrWhiteSpace(id)) return null;
            id = id.Trim();
            return _providers.FirstOrDefault(p => string.Equals(p.Info.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public void SetLocalAvailability(string id, bool available)
        {
            lock (_localAvailability)
            {
                _localAvailability[id] = available;
            }
        }

        public bool IsLocalAvailable(string id)
        {
            lock (_localAvailability)
            {
                bool v;
                return _localAvailability.TryGetValue(id, out v) && v;
            }
        }

        internal void SetLocalModelHint(string id, string model)
        {
            lock (_localModelHints) _localModelHints[id] = model;
        }

        internal string GetLocalModelHint(string id)
        {
            lock (_localModelHints)
            {
                string hint;
                return _localModelHints.TryGetValue(id, out hint) ? hint : null;
            }
        }

        public Task<IReadOnlyList<string>> RefreshLocalModelHintAsync(string id, CancellationToken ct)
        {
            return RefreshLocalModelHintAsync(id, Get(id), ct);
        }

        // Adapter-injected: the probe passes its per-probe instance
        // so the hint refresh never reads/writes shared-instance
        // state another probe or Settings test is reconfiguring.
        // Returns the listed model count so the local probe can
        // reuse this single list as its connection verdict instead
        // of listing a second time inside the same 2s budget.
        public async Task<IReadOnlyList<string>> RefreshLocalModelHintAsync(string id,
            IProviderAdapter adapter, CancellationToken ct)
        {
            if (adapter == null)
            {
                lock (_localModelHints) _localModelHints[id] = null;
                return new List<string>();
            }
            IReadOnlyList<string> models;
            try
            {
                models = await adapter.ListModelsAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // Failed refresh clears the stale hint: a hint for
                // a model the local server no longer serves must
                // not keep routing LocalOnly sends.
                lock (_localModelHints) _localModelHints[id] = null;
                throw;
            }
            lock (_localModelHints)
            {
                if (models != null && models.Count > 0)
                    _localModelHints[id] = models[0];
                else
                    _localModelHints[id] = null;
            }
            return models ?? new List<string>();
        }
    }
}
