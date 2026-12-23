using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Storage;

namespace OMNIX.Core.AiGateway.Adapters
{
    /// <summary>
    /// Mistral AI cloud adapter. Mistral exposes an OpenAI-compatible /v1 API and provides
    /// a Free mode with limited usage/rate limits. Availability still depends on account/region.
    /// </summary>
    public sealed class MistralAdapter : IProviderAdapter
    {
        private readonly OpenAiCompatibleClient _client;
        private ProviderCredentials _creds;

        public MistralAdapter()
        {
            _client = new OpenAiCompatibleClient("https://api.mistral.ai/v1", "Mistral AI");
            Info = new ProviderInfo
            {
                Id = "mistral",
                DisplayName = "Mistral",
                Kind = ProviderKind.Cloud,
                Vision = VisionSupport.DependsOnModel,
                DefaultModel = "",
                RequiresApiKey = true,
                AccessProfile = ProviderAccessProfile.AccountDependent,
                AccessNotes = "Paid API since Nov 2026: Free mode excludes API access (HTTP 402) until prepaid credits are enabled. See ProviderRegistry for dated evidence.",
                Notes = "OpenAI-compatible Mistral API. Models are loaded dynamically from the account."
            };
        }

        public ProviderInfo Info { get; private set; }

        public void Configure(ProviderCredentials credentials)
        {
            _creds = credentials ?? new ProviderCredentials();
            _client.SetModel(Model);
        }

        private string Model
        {
            get
            {
                return _creds != null && !string.IsNullOrWhiteSpace(_creds.Model)
                    ? _creds.Model.Trim()
                    : "";
            }
        }

        private string ApiKey { get { return _creds != null ? _creds.ApiKey : null; } }

        public Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(Model))
                throw Errors.OmnixException.Model("Select a Mistral model from Load Models first (no model is selected).");
            if (request != null && request.HasImages && !SupportsVisionNow())
                throw Errors.OmnixException.Model(
                    "Mistral model '" + Model + "' is not known by OMNIX as Vision-capable. Pick a multimodal Mistral model from Load models, or send text-only context.");

            return _client.SendAsync(request, ApiKey, Model, onDelta, ct);
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            return _client.ListModelsAsync(ApiKey, ct);
        }

        public async Task<bool> TestConnectionAsync(CancellationToken ct)
        {
            try
            {
                var models = await ListModelsAsync(ct).ConfigureAwait(false);
                return models != null && models.Count > 0;
            }
            catch (OperationCanceledException)
            {
                // Stop/timeout of the caller is not "connection failed":
                // swallowing it mislabels the model/provider as broken.
                if (ct.IsCancellationRequested) throw;
                return false;
            }
            catch
            {
                return false;
            }
        }

        public bool SupportsVisionNow()
        {
            string m = (Model ?? string.Empty).ToLowerInvariant();
            bool flag = m.Contains("pixtral") ||
                   m.Contains("ministral-3") ||
                   m.Contains("mistral-small-4") ||
                   m.Contains("mistral-medium-3.5") ||
                   m.Contains("mistral-large-3") ||
                   m.Contains("vision");
            return VisionCapability.Effective(Info.Id, Model, flag, false);
        }
    }
}
