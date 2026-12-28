using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;
namespace OMNIX.Core.AiGateway.Adapters
{
    public sealed class CloudflareAdapter : IProviderAdapter
    {
        // One immutable snapshot swapped by a single volatile write:
        // separate _client/_credentials fields let a concurrent
        // Configure pair account A's key with account B's endpoint.
        private sealed class Snapshot
        {
            public readonly OpenAiCompatibleClient Client;
            public readonly ProviderCredentials Credentials;
            public Snapshot(OpenAiCompatibleClient client,
                ProviderCredentials credentials)
            {
                Client = client;
                Credentials = credentials;
            }
        }
        private volatile Snapshot _snapshot;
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
            // BuildCredentials turns into the base URL) is missing.
            // Exact base shape only: host-only validation let the key
            // go to an arbitrary path/port on api.cloudflare.com.
            string baseUrl = (creds.BaseUrl ?? "").Trim().TrimEnd('/');
            if (!ProviderProtocol.IsCloudflareBaseUrl(baseUrl))
                throw Errors.OmnixException.Model(
                    "Enter your Cloudflare account ID first (32 hexadecimal characters).");
            var client = new OpenAiCompatibleClient(baseUrl, "Cloudflare", catalogPath:
                "../models/search?format=openrouter&task=Text%20Generation&per_page=100", pagedCatalog:true);
            _snapshot = new Snapshot(client, creds);
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            Snapshot snapshot = _snapshot;
            if (snapshot == null)
                throw Errors.OmnixException.Model("Enter your Cloudflare account ID first.");
            return snapshot.Client.ListModelsAsync(snapshot.Credentials.ApiKey,ct);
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
            Snapshot snapshot = _snapshot;
            if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.Credentials.Model))
                throw Errors.OmnixException.Model("Select a model first.");
            return snapshot.Client.SendAsync(request,snapshot.Credentials.ApiKey,snapshot.Credentials.Model.Trim(),delta,ct);
        }
        public bool SupportsVisionNow()
        {
            Snapshot snapshot = _snapshot;
            return VisionCapability.Effective(Info.Id,
                snapshot != null ? snapshot.Credentials.Model : null, false, false);
        }
    }
}
