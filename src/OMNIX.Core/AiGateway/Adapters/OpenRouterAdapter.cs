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
    /// OpenRouter adapter. Live model metadata is used to prioritize openrouter/free and models
    /// whose current pricing is zero / whose id ends in :free. Availability, provider privacy
    /// policies and quotas can change at runtime. Live catalog bodies/counts are bounded before
    /// materialization so discovery cannot grow an Office process without limit.
    /// </summary>
    public sealed class OpenRouterAdapter : IProviderAdapter
    {
        private const int MaxCatalogBytes = 8 * 1024 * 1024;
        private const int MaxModels = 5000;

        private readonly OpenAiCompatibleClient _client;
        private readonly HttpClient _probeClient;
        private volatile ProviderCredentials _creds;
        private HashSet<string> _visionModels;
        private DateTime _visionModelsAtUtc;

        public OpenRouterAdapter()
        {
            _client = new OpenAiCompatibleClient("https://openrouter.ai/api/v1", "OpenRouter",
                new Dictionary<string, string>
                {
                    { "X-Title", "OMNIX" }
                });
            _probeClient = HttpClientFactory.Create(TimeSpan.FromSeconds(20));
            Info = new ProviderInfo
            {
                Id = "openrouter",
                DisplayName = "OpenRouter — free models available",
                Kind = ProviderKind.Cloud,
                Vision = VisionSupport.DependsOnModel,
                DefaultModel = "",
                RequiresApiKey = true,
                AccessProfile = ProviderAccessProfile.FreeModelsAvailable,
                AccessNotes = "openrouter/free automatically selects from currently available free models; individual :free variants are also listed first.",
                Notes = "Many models in one API. Free models are discovered dynamically and listed before paid models."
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

        private string Model { get { return _creds == null || string.IsNullOrEmpty(_creds.Model) ? "" : _creds.Model.Trim(); } }
        private string ApiKey { get { return _creds != null ? _creds.ApiKey : null; } }

        public async Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(Model))
                throw OmnixException.Model("Select an OpenRouter model from Load Models first (no model is selected).");
            if (request != null && request.HasImages && !SupportsVisionNow())
                throw OmnixException.Model(
                    "OpenRouter model '" + Model + "' is not known to accept images (Vision). " +
                    "Use Load models and pick one with image input, choose openrouter/free, or send text only.");
            return await _client.SendAsync(request, ApiKey, Model, onDelta, ct).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/models"))
                {
                    string catalogKey;
                    if (!ProviderProtocol.TryCleanApiKey(ApiKey, out catalogKey))
                        throw OmnixException.Auth("OpenRouter API key contains invalid characters (spaces or line breaks). Re-enter the key in Settings." +
                            "; category=invalid_api_key_format");
                    if (catalogKey != null)
                        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + catalogKey); // base64-style keys contain / and =

                    using (var response = await _probeClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                            throw HttpStatusMapper.Map((int)response.StatusCode, err, "OpenRouter",
                                OpenAiCompatibleClient.RetryAfterSeconds(response),
                                false, false);
                        }

                        string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxCatalogBytes, ct).ConfigureAwait(false);
                        var root = ProviderProtocol.ParseCatalogRoot(json);
                        int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                        if (catalogError.HasValue)
                            throw HttpStatusMapper.Map(catalogError.Value, "", "OpenRouter",
                                ProviderProtocol.EmbeddedRetryAfterSeconds(root),
                                false, false);
                        if (ProviderProtocol.HasEmbeddedError(root))
                            throw OmnixException.Provider(
                                "OpenRouter model catalog returned an embedded error." +
                                "; category=embedded_error; provider_response_body=REDACTED");
                        var all = new List<string>();
                        var free = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var vision = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        // {value}-wrapped data/entry/id is the
                        // same catalog (HuggingFace shape).
                        var data = ProviderProtocol.NavArray(root["data"]) ??
                            ProviderProtocol.ValueArray(root["data"]);
                        var seenIds = new HashSet<string>(StringComparer.Ordinal);
                        if (data != null)
                        foreach (JToken entryToken in data)
                        {
                            var m = ProviderProtocol.CatalogEntryObject(entryToken);
                            if (m == null) continue;
                            if (all.Count >= MaxModels) break;
                            string id = ProviderProtocol.NormalizeModelId(
                                ProviderProtocol.CatalogEntryId(m));
                            if (id == null) continue;
                            // Duplicates must not consume the cap
                            // before later unique models are read;
                            // free/vision scan still runs per row.
                            if (seenIds.Add(id)) all.Add(id);

                            if (IsFreeModel(m, id)) free.Add(id);

                            try
                            {
                                var architecture = ProviderProtocol
                                    .NavObject(m["architecture"]);
                                var modalities = architecture == null
                                    ? null : ProviderProtocol.NavArray(
                                        architecture["input_modalities"]);
                                if (modalities != null && modalities.Any(t => string.Equals(ProviderProtocol.ScalarText(t), "image", StringComparison.OrdinalIgnoreCase)))
                                    vision.Add(id);
                            }
                            catch { }
                        }

                        // Official free-router alias may not always be emitted by /models; keep it as
                        // an explicit top-level choice. Capability selection can still fail at runtime
                        // if OpenRouter's current privacy/capacity policy has no eligible endpoint.
                        // An empty/missing catalog is CatalogUnavailable
                        // upstream, not "Connected with 1 model": the
                        // alias must not invent a catalog (it also made
                        // a rejected key look connected, since /models
                        // is public).
                        if (all.Count == 0)
                        {
                            _visionModels = null;
                            _visionModelsAtUtc = DateTime.MinValue;
                            return all;
                        }
                        if (!all.Any(x => string.Equals(x, "openrouter/free", StringComparison.OrdinalIgnoreCase)))
                            all.Add("openrouter/free");
                        free.Add("openrouter/free");
                        // The free router substitutes varying underlying
                        // models; claiming vision for the alias sends
                        // images to whichever model it picks. Unknown
                        // stays no-vision until a concrete model is
                        // catalogued with image modality.

                        _visionModels = vision;
                        _visionModelsAtUtc = DateTime.UtcNow;
                        VisionCapability.RecordCatalogVision(
                            Info.Id, ApiKey, vision);

                        return all
                            .Distinct(StringComparer.Ordinal)
                            .OrderByDescending(x => string.Equals(x, "openrouter/free", StringComparison.OrdinalIgnoreCase))
                            .ThenByDescending(x => free.Contains(x))
                            .ThenBy(x => x, StringComparer.OrdinalIgnoreCase)
                            .Take(MaxModels)
                            .ToList();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (!ct.IsCancellationRequested)
                    throw OmnixException.Timeout("OpenRouter model discovery timed out.");
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw OmnixException.Network(
                    ProviderProtocol.TransportErrorDetails("OpenRouter", ex));
            }
            catch (OmnixException) { throw; }
            catch (Exception ex)
            { throw OmnixException.Provider(ProviderProtocol.TransportErrorDetails("OpenRouter", ex)); }
        }

        private static bool IsFreeModel(JToken model, string id)
        {
            if (string.Equals(id, "openrouter/free", StringComparison.OrdinalIgnoreCase)) return true;
            if (id.EndsWith(":free", StringComparison.OrdinalIgnoreCase)) return true;

            try
            {
                // Pricing arrives as strings today, numbers on some
                // routes; a per-request fee also makes a model paid even
                // when token prices are zero. Unknown/absent pricing is
                // never "free".
                decimal p, c, r;
                var pricing = ProviderProtocol.NavObject(
                    (model as JObject) == null ? null
                        : ((JObject)model)["pricing"]);
                if (pricing != null &&
                    TryPrice(pricing["prompt"], out p) &&
                    TryPrice(pricing["completion"], out c) &&
                    (!TryPrice(pricing["request"], out r) || r == 0m))
                    return p == 0m && c == 0m;
            }
            catch { }

            return false;
        }

        private static bool TryPrice(JToken token, out decimal value)
        {
            value = 0m;
            // {value:"0"} pricing is the same price;
            // reading it unknown hid a free route.
            token = ProviderProtocol.UnwrapValue(token);
            if (token == null) return false;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            {
                try { value = (decimal)token; return true; }
                catch { return false; }
            }
            string text = ProviderProtocol.SafeString(token);
            return text != null && decimal.TryParse(text,
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out value);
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
            // The free-router alias substitutes varying models; it is
            // vision-capable only if a concrete catalogued route
            // proved image modality (net0937).
            var fresh = FreshVisionModels;
            bool flag = (fresh != null && fresh.Contains(Model)) ||
                VisionCapability.CatalogSaysVision(Info.Id, ApiKey, Model);
            return VisionCapability.Effective(Info.Id, Model, flag, false);
        }

    }
}
