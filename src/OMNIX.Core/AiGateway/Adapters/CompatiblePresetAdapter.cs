using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;

namespace OMNIX.Core.AiGateway.Adapters
{
    /// <summary>
    /// OpenAI-compatible cloud preset driven by the pure ProviderPresets catalog.
    /// Known free models are surfaced first in the live catalog; OMNIX never falls
    /// back to a paid model on its own. Keyless presets (Kilo) work with no key;
    /// an optional key is still sent when the user saved one.
    /// </summary>
    public sealed class CompatiblePresetAdapter : IProviderAdapter
    {
        private readonly ProviderPreset _preset;
        private readonly OpenAiCompatibleClient _client;
        private volatile ProviderCredentials _credentials = new ProviderCredentials();
        public ProviderInfo Info { get; private set; }

        public CompatiblePresetAdapter(ProviderPreset preset)
        {
            if (preset == null) throw new ArgumentNullException("preset");
            _preset = preset;
            _client = new OpenAiCompatibleClient(preset.BaseUrl, preset.DisplayName,
                catalogPath: preset.Id == "siliconflow" ? "models?sub_type=chat" : null);
            Info = new ProviderInfo
            {
                Id = preset.Id,
                DisplayName = preset.DisplayName,
                Kind = ProviderKind.Cloud,
                Vision = VisionSupport.DependsOnModel,
                RequiresApiKey = preset.RequiresApiKey,
                DefaultModel = "", // never preselect from preset
                AccessProfile = preset.AccessProfile,
                AccessNotes = preset.AccessNotes,
                OfficialWebsiteUrl = preset.WebsiteUrl,
                ApiKeyUrl = preset.ApiKeyUrl,
                AccessVerificationUrl = preset.AccessVerificationUrl,
                AccessVerifiedUtc = preset.AccessVerifiedUtc
            };
        }

        public void Configure(ProviderCredentials credentials)
        {
            _credentials = credentials ?? new ProviderCredentials();
            _client.SetModel(Model);
        }

        private string Model
        {
            get
            {
                return string.IsNullOrWhiteSpace(_credentials.Model)
                    ? "" : _credentials.Model.Trim();
            }
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            // Snapshot once: a concurrent Configure (another pane) must
            // not swap the key mid-call, and a key-requiring preset with
            // no key fails friendly instead of a raw 401 catalog error.
            var credentials = _credentials;
            if (_preset.RequiresApiKey &&
                string.IsNullOrWhiteSpace(credentials.ApiKey))
                throw Errors.OmnixException.Auth(
                    "Enter your " + _preset.DisplayName + " API key first.");
            var live = await _client.ListModelsAsync(credentials.ApiKey, ct).ConfigureAwait(false);
            return ProviderPresets.OrderModels(_preset, live);
        }

        public Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            var credentials = _credentials;
            string model = string.IsNullOrWhiteSpace(credentials.Model)
                ? "" : credentials.Model.Trim();
            if (string.IsNullOrWhiteSpace(model))
                throw Errors.OmnixException.Model("Select a model first.");
            return _client.SendAsync(request, credentials.ApiKey, model, onDelta, ct);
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

        // Known-model table + user override decide; unknown preset models stay text-only.
        public bool SupportsVisionNow() { return VisionCapability.Effective(Info.Id, Model, false, false); }
    }
}
