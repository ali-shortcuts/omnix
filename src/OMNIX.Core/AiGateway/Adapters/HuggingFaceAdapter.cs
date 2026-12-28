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
        private volatile ProviderCredentials _creds;
        private HashSet<string> _visionModels;
        private DateTime _visionModelsAtUtc;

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
            var next = credentials ?? new ProviderCredentials();
            // Vision evidence belongs to the account/catalog it was
            // read from: a key rotation must not keep the previous
            // account's vision set alive.
            if (!string.Equals(_creds != null ? _creds.ApiKey : null,
                    next.ApiKey, StringComparison.Ordinal))
            {
                _visionModels = null;
                _visionModelsAtUtc = DateTime.MinValue;
            }
            _creds = next;
            _client.SetModel(Model);
        }

        private HashSet<string> FreshVisionModels
        {
            get
            {
                // Catalog evidence older than 12h is stale: model
                // modalities change; re-Detect refreshes it. The
                // known-model table in VisionCapability still applies.
                if (_visionModels == null ||
                    DateTime.UtcNow - _visionModelsAtUtc > TimeSpan.FromHours(12))
                    return null;
                return _visionModels;
            }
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
                        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + catalogKey); // base64-style keys contain / and =

                    using (var response = await _catalogClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                            throw HttpStatusMapper.Map((int)response.StatusCode, err, "Hugging Face",
                                OpenAiCompatibleClient.RetryAfterSeconds(response),
                                false, false);
                        }

                        string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxCatalogBytes, ct).ConfigureAwait(false);
                        var root = ProviderProtocol.ParseCatalogRoot(json);
                        int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                        if (catalogError.HasValue)
                            throw HttpStatusMapper.Map(catalogError.Value, "", "Hugging Face",
                                ProviderProtocol.EmbeddedRetryAfterSeconds(root),
                                false, false);
                        if (ProviderProtocol.HasEmbeddedError(root))
                            throw OmnixException.Provider(
                                "Hugging Face model catalog returned an embedded error." +
                                "; category=embedded_error; provider_response_body=REDACTED");
                        var baseModels = new List<string>();
                        var freeRoutes = new HashSet<string>(StringComparer.Ordinal);
                        var vision = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        // {value}-wrapped data/entry/id is the
                        // same catalog; bare casts emptied it
                        // and lost vision/free-route metadata.
                        var data = ProviderProtocol.NavArray(root["data"]) ??
                            ProviderProtocol.ValueArray(root["data"]);
                        var seenBase = new HashSet<string>(StringComparer.Ordinal);
                        if (data != null)
                        foreach (JToken entryToken in data)
                        {
                            var m = ProviderProtocol.CatalogEntryObject(entryToken);
                            if (m == null) continue;
                            if (baseModels.Count >= MaxModels) break;
                            string id = ProviderProtocol.NormalizeModelId(
                                ProviderProtocol.CatalogEntryId(m));
                            if (id == null) continue;
                            if (seenBase.Add(id)) baseModels.Add(id);

                            bool visionCapable = false;
                            try
                            {
                                var architecture = ProviderProtocol
                                    .NavObject(m["architecture"]);
                                var modalities = architecture == null
                                    ? null : ProviderProtocol.NavArray(
                                        architecture["input_modalities"]);
                                visionCapable = modalities != null && modalities.Any(x =>
                                    string.Equals(ProviderProtocol.ScalarText(x), "image", StringComparison.OrdinalIgnoreCase));
                                if (visionCapable) vision.Add(id);
                            }
                            catch { }

                            try
                            {
                                var providers = ProviderProtocol
                                    .NavArray(m["providers"]);
                                if (providers == null)
                                {
                                    var single = ProviderProtocol
                                        .NavObject(m["providers"]);
                                    if (single == null) continue;
                                    providers = new JArray(single);
                                }
                                // Bound per-model provider scan and total
                                // routes: MaxModels alone does not stop one
                                // model carrying a huge providers array.
                                foreach (var provider in providers
                                             .Select(ProviderProtocol.NavObject)
                                             .Where(x => x != null).Take(64))
                                {
                                    if (freeRoutes.Count >= MaxModels) break;
                                    if (!string.Equals(ProviderProtocol.ScalarText(provider["status"]), "live", StringComparison.OrdinalIgnoreCase) ||
                                        ProviderProtocol.SafeBool(provider["is_free"]) != true)
                                        continue;

                                    string providerId = (ProviderProtocol.ScalarText(provider["provider"]) ?? "").Trim();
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

                        // Empty catalog: report no models (upstream
                        // CatalogUnavailable) instead of inventing a
                        // one-row catalog from the current selection,
                        // which made TestConnection pass on a dead
                        // endpoint/key.
                        if (baseModels.Count == 0 && freeRoutes.Count == 0)
                        {
                            _visionModels = null;
                            _visionModelsAtUtc = DateTime.MinValue;
                            return new List<string>();
                        }
                        _visionModels = vision;
                        _visionModelsAtUtc = DateTime.UtcNow;
                        VisionCapability.RecordCatalogVision(
                            Info.Id, ApiKey, vision);

                        var ordered = new List<string>();
                        ordered.AddRange(freeRoutes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                        ordered.AddRange(baseModels.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

                        // Catalog lists only what the endpoint listed:
                        // never invent a row for the selected/empty
                        // model the endpoint did not return. A selected
                        // model the endpoint DID return goes first so
                        // the cap cannot drop the user's selection.
                        if (!string.IsNullOrWhiteSpace(Model) &&
                            ordered.Contains(Model))
                        {
                            ordered.Remove(Model);
                            ordered.Insert(0, Model);
                        }
                        return ordered.Distinct(StringComparer.Ordinal).Take(MaxModels).ToList();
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
                    ProviderProtocol.TransportErrorDetails("Hugging Face", ex));
            }
            catch (OmnixException) { throw; }
            catch (Exception ex)
            { throw OmnixException.Provider(ProviderProtocol.TransportErrorDetails("Hugging Face", ex)); }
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
            var fresh = FreshVisionModels;
            bool flag = (fresh != null &&
                (fresh.Contains(Model) || fresh.Contains(baseId))) ||
                VisionCapability.CatalogSaysVision(Info.Id, ApiKey, Model) ||
                VisionCapability.CatalogSaysVision(Info.Id, ApiKey, baseId);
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
