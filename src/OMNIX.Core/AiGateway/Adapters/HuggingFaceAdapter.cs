using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Storage;

namespace OMNIX.Core.AiGateway.Adapters
{
    /// <summary>
    /// Hugging Face Inference Providers adapter.
    ///
    /// Hugging Face exposes an OpenAI-compatible router at router.huggingface.co/v1 and a live
    /// /models catalog containing architecture/provider metadata. When the catalog marks a live
    /// provider route is_free=true, OMNIX exposes the exact model:provider route first. Catalog
    /// bodies/counts are hard-bounded before materialization inside the Office host.
    /// </summary>
    public sealed class HuggingFaceAdapter : IProviderAdapter
    {
        private const string BaseUrl = "https://router.huggingface.co/v1";
        private const int MaxCatalogBytes = 8 * 1024 * 1024;
        private const int MaxModels = 5000;

        private readonly OpenAiCompatibleClient _client;
        private readonly HttpClient _catalogClient;
        private ProviderCredentials _creds;
        private HashSet<string> _visionModels;

        public HuggingFaceAdapter()
        {
            _client = new OpenAiCompatibleClient(BaseUrl, "Hugging Face");
            _catalogClient = HttpClientFactory.Create(TimeSpan.FromSeconds(20));
            Info = new ProviderInfo
            {
                Id = "huggingface",
                DisplayName = "Hugging Face",
                Kind = ProviderKind.Cloud,
                Vision = VisionSupport.DependsOnModel,
                DefaultModel = "",
                RequiresApiKey = true,
                AccessProfile = ProviderAccessProfile.AccountDependent,
                AccessNotes = "Free accounts get no inference credits since Nov 2026; credits must be purchased. See ProviderRegistry for dated evidence.",
                Notes = "OpenAI-compatible Hugging Face router across many inference providers. Availability, pricing and free promotions are discovered dynamically."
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

        public async Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(Model))
                throw Errors.OmnixException.Model("Select a Hugging Face model from Load Models first (no model is selected).");
            if (request != null && request.HasImages && !SupportsVisionNow())
            {
                throw OmnixException.Model(
                    "Hugging Face model '" + Model + "' is not known to accept images. Use Load models and choose a Vision-capable model, or send text-only context.");
            }

            return await _client.SendAsync(request, ApiKey, Model, onDelta, ct).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/models"))
                {
                    string catalogKey;
                    if (!ProviderProtocol.TryCleanApiKey(ApiKey, out catalogKey))
                        throw OmnixException.Auth("Hugging Face API key contains invalid characters (spaces or line breaks). Re-enter the key in Settings." +
                            "; category=invalid_api_key_format");
                    if (catalogKey != null)
                        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", catalogKey);

                    using (var response = await _catalogClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                            throw HttpStatusMapper.Map((int)response.StatusCode, err, "Hugging Face",
                                OpenAiCompatibleClient.RetryAfterSeconds(response));
                        }

                        string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxCatalogBytes, ct).ConfigureAwait(false);
                        var root = ProviderProtocol.ParseObjectBounded(json);
                        int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                        if (catalogError.HasValue)
                            throw HttpStatusMapper.Map(catalogError.Value, "", "Hugging Face",
                                ProviderProtocol.EmbeddedRetryAfterSeconds(root));
                        if (ProviderProtocol.HasEmbeddedError(root))
                            throw OmnixException.Provider(
                                "Hugging Face model catalog returned an embedded error." +
                                "; category=embedded_error; provider_response_body=REDACTED");
                        var baseModels = new List<string>();
                        var freeRoutes = new HashSet<string>(StringComparer.Ordinal);
                        var vision = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                        if (catalogError.HasValue)
                            throw HttpStatusMapper.Map(catalogError.Value, "", "Hugging Face",
                                ProviderProtocol.EmbeddedRetryAfterSeconds(root));
                        if (ProviderProtocol.HasEmbeddedError(root))
                            throw OmnixException.Provider(
                                "Hugging Face model catalog returned an embedded error.; category=embedded_error; provider_response_body=REDACTED");
                        var data = root["data"] as JArray;
                        var seenBase = new HashSet<string>(StringComparer.Ordinal);
                        if (data != null)
                        foreach (var m in data.OfType<JObject>())
                        {
                            if (baseModels.Count >= MaxModels) break;
                            string id = ProviderProtocol.NormalizeModelId(
                                ProviderProtocol.SafeString(m["id"]));
                            if (id == null) continue;
                            baseModels.Add(id);

                            bool visionCapable = false;
                            try
                            {
                                var modalities = m.SelectToken("architecture.input_modalities") as JArray;
                                visionCapable = modalities != null && modalities.Any(x =>
                                    string.Equals(ProviderProtocol.SafeString(x), "image", StringComparison.OrdinalIgnoreCase));
                                if (visionCapable) vision.Add(id);
                            }
                            catch { }

                            try
                            {
                                var providers = m["providers"] as JArray;
                                if (providers == null) continue;
                                // Bound per-model provider scan and total
                                // routes: MaxModels alone does not stop one
                                // model carrying a huge providers array.
                                foreach (var provider in providers.OfType<JObject>().Take(64))
                                {
                                    if (freeRoutes.Count >= MaxModels) break;
                                    if (!string.Equals(ProviderProtocol.SafeString(provider["status"]), "live", StringComparison.OrdinalIgnoreCase) ||
                                        ProviderProtocol.SafeBool(provider["is_free"]) != true)
                                        continue;

                                    string providerId = (ProviderProtocol.SafeString(provider["provider"]) ?? "").Trim();
                                    if (providerId.Length == 0 || providerId.Length > 128 ||
                                        providerId.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0) continue;
                                    string route = id + ":" + providerId;
                                    if (route.Length > ProviderProtocol.MaxModelIdChars) continue;
                                    freeRoutes.Add(route);
                                    if (visionCapable) vision.Add(route);
                                }
                            }
                            catch { }
                        }

                        _visionModels = vision;

                        var ordered = new List<string>();
                        ordered.AddRange(freeRoutes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                        ordered.AddRange(baseModels.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

                        // Keep the user's current model selectable even if
                        // the catalog dropped it — but never invent an empty row:
                        // no empty-string model entry when none is selected.
                        if (!string.IsNullOrWhiteSpace(Model) &&
                            !ordered.Any(x => string.Equals(x, Model, StringComparison.OrdinalIgnoreCase)))
                            ordered.Add(Model);

                        return ordered.Distinct(StringComparer.Ordinal).Take(MaxModels + 1).ToList();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (!ct.IsCancellationRequested)
                    throw OmnixException.Timeout("Hugging Face model discovery timed out.");
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw OmnixException.Network(
                    ProviderProtocol.TransportErrorDetails("Hugging Face", ex.GetType().Name));
            }
            catch (OmnixException) { throw; }
            catch (Exception ex)
            { throw OmnixException.Provider(ProviderProtocol.TransportErrorDetails("Hugging Face", ex.GetType().Name)); }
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
            string baseId = StripRoutingSuffix(Model);
            bool flag = _visionModels != null &&
                (_visionModels.Contains(Model) || _visionModels.Contains(baseId));
            return VisionCapability.Effective(Info.Id, Model, flag, false);
        }

        private static string StripRoutingSuffix(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return string.Empty;
            int colon = model.LastIndexOf(':');
            if (colon <= 0) return model;
            return model.Substring(0, colon);
        }
    }
}
