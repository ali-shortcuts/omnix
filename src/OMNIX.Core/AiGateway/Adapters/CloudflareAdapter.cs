using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;
namespace OMNIX.Core.AiGateway.Adapters
{
    public sealed class CloudflareAdapter : IProviderAdapter
    {
        private OpenAiCompatibleClient _client;
        private ProviderCredentials _credentials;
        public ProviderInfo Info { get; private set; }
        public CloudflareAdapter()
        {
            Info = new ProviderInfo { Id="cloudflare", DisplayName="Cloudflare", Kind=ProviderKind.Cloud,
                RequiresApiKey=true, Vision=VisionSupport.DependsOnModel, DefaultModel="" };
        }
        public void Configure(ProviderCredentials credentials)
        {
            // Build first: a failed Configure must not leave new credentials
            // paired with the previous account's client/endpoint.
            var creds = credentials ?? new ProviderCredentials();
            // Friendly, key-safe failure instead of ArgumentException
            // from the client constructor when the account ID (which
            // BuildCredentials turns into the base URL) is missing;
            // and the key may only ever go to Cloudflare's own host.
            string baseUrl = (creds.BaseUrl ?? "").Trim().TrimEnd('/');
            Uri parsed;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out parsed) ||
                parsed.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(parsed.Host, "api.cloudflare.com",
                    StringComparison.OrdinalIgnoreCase))
                throw Errors.OmnixException.Model(
                    "Enter your Cloudflare account ID first (32 hexadecimal characters).");
            var client = new OpenAiCompatibleClient(baseUrl, "Cloudflare", catalogPath:
                "../models/search?format=openrouter&task=Text%20Generation&per_page=100", pagedCatalog:true);
            _credentials = creds;
            _client = client;
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            if (_client == null || _credentials == null)
                throw Errors.OmnixException.Model("Enter your Cloudflare account ID first.");
            return _client.ListModelsAsync(_credentials.ApiKey,ct);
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
                if (ct.IsCancellationRequested) throw;
                return false;
            }
            catch { return false; }
        }
        public Task<ChatResponse> SendAsync(ChatRequest request,Action<string> delta,CancellationToken ct)
        {
            if (_client == null || _credentials == null || string.IsNullOrWhiteSpace(_credentials.Model))
                throw Errors.OmnixException.Model("Select a model first.");
            return _client.SendAsync(request,_credentials.ApiKey,_credentials.Model.Trim(),delta,ct);
        }
        public bool SupportsVisionNow() { return VisionCapability.Effective(Info.Id, _credentials != null ? _credentials.Model : null, false, false); }
    }
}
