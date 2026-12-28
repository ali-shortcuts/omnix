using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Storage;

namespace OMNIX.Core.AiGateway.Adapters
{
    /// <summary>
    /// Cerebras Inference cloud adapter. The public API is OpenAI-compatible. Current official
    /// pricing advertises a free trial/credits for new accounts rather than an unlimited permanent
    /// free API tier, so OMNIX labels this provider conservatively and never promises free usage.
    /// </summary>
    public sealed class CerebrasAdapter : IProviderAdapter
    {
        private readonly OpenAiCompatibleClient _client;
        private volatile ProviderCredentials _creds;

        public CerebrasAdapter()
        {
            _client = new OpenAiCompatibleClient("https://api.cerebras.ai/v1", "Cerebras");
            Info = new ProviderInfo
            {
                Id = "cerebras",
                DisplayName = "Cerebras",
                Kind = ProviderKind.Cloud,
                Vision = VisionSupport.No,
                DefaultModel = "",
                RequiresApiKey = true,
                AccessProfile = ProviderAccessProfile.AccountDependent,
                AccessNotes = "One-time $5 trial credit (30 days) after adding a verified payment method; no permanent free tier. See ProviderRegistry for dated evidence.",
                Notes = "Very fast OpenAI-compatible inference. Current OMNIX integration is text-only."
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
                throw Errors.OmnixException.Model("Select a Cerebras model from Load Models first (no model is selected).");
            if (request != null && request.HasImages)
                throw Errors.OmnixException.Model(
                    "Cerebras is configured as text-only in this OMNIX build, so the selected model cannot analyse images. Send text-only context.");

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

        // SendAsync rejects images unconditionally in this build, so the
        // gateway must never be told vision works (override/table included).
        public bool SupportsVisionNow() { return false; }
    }
}
