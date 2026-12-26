using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Storage;

namespace OMNIX.Core.AiGateway.Adapters
{
    /// <summary>
    /// Custom provider: any OpenAI-compatible endpoint (Name + Base URL + optional API Key + Model).
    /// Loopback endpoints (localhost / 127.0.0.1 / ::1) are classified as Local after Configure,
    /// so Privacy Mode can use a local custom server without pretending data leaves the PC.
    /// Public custom endpoints MUST use HTTPS; loopback/private-LAN HTTP is the
    /// user's explicit intent (Ollama/LM Studio/LAN box) but non-loopback stays
    /// Cloud for privacy. Cloud metadata/link-local targets are always blocked.
    /// Full decision: EndpointPolicy + docs/SECURITY.md.
    /// </summary>
    public sealed class CustomOpenAiCompatibleAdapter : IProviderAdapter
    {
        private ProviderCredentials _creds;
        private string _baseUrl;
        private CustomApiMode _mode = CustomApiMode.OpenAi;

        public CustomOpenAiCompatibleAdapter(string id = "custom")
        {
            Info = new ProviderInfo
            {
                Id = id,
                DisplayName = "Custom Provider",
                Kind = ProviderKind.Cloud,
                Vision = VisionSupport.DependsOnModel,
                DefaultModel = "",
                RequiresApiKey = true,
                AccessProfile = ProviderAccessProfile.CustomEndpoint,
                AccessNotes = "API key is optional. Loopback endpoints are local; private-LAN endpoints may use HTTP (explicit user intent) but are treated as cloud for privacy; public endpoints must use HTTPS. Cloud metadata addresses are always blocked.",
                Notes = "OpenAI, Anthropic or Gemini-compatible Base URL, model, and optional API key."
            };
        }

        public ProviderInfo Info { get; private set; }

        public void Configure(ProviderCredentials credentials)
        {
            // Validate into locals first: a rejected endpoint must not leave
            // new credentials/mode paired with the previous endpoint, or a
            // later SendAsync would ship key+document to the stale URL.
            var creds = credentials ?? new ProviderCredentials();
            string url = creds.BaseUrl;
            // No saved-settings fallback: Configure receives either
            // the gateway's BuildCredentials (which already supplies
            // the saved endpoint/model) or Settings' transient
            // displayed fields. Falling back here sent a typed key
            // to the OLD saved endpoint when the displayed Base URL
            // box was blank, and probed the saved model instead of
            // the displayed one. Blank fails validation honestly.
            var mode = ProviderProtocol.ParseMode(creds.ApiType);
            Uri parsed = new Uri(NormalizeBaseUrl(url, mode));
            string baseUrl = parsed.AbsoluteUri.TrimEnd('/');
            var kind = IsLoopbackEndpoint(parsed) ? ProviderKind.Local : ProviderKind.Cloud;
            string notes = kind == ProviderKind.Local
                ? "Loopback custom endpoint: treated as Local AI; request data stays on this PC unless that local server forwards it elsewhere."
                : EndpointPolicy.Classify(parsed.Host) == EndpointClass.PrivateLan
                    ? "Private-LAN custom endpoint: data goes to that LAN server (clear-text HTTP allowed only because you configured it); OMNIX cloud privacy rules apply."
                    : "Remote HTTPS custom endpoint: treated as Cloud; OMNIX cloud privacy rules apply. Cost, retention and limits are defined by the endpoint owner.";

            _creds = creds;
            _mode = mode;
            _baseUrl = baseUrl;
            Info.Kind = kind;
            Info.AccessNotes = notes;
        }

        public Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            string model = _creds != null ? _creds.Model : null;
            if (string.IsNullOrWhiteSpace(model))
                throw OmnixException.Model("Select or enter a model ID for the custom provider first.");
            return ActiveClient().SendAsync(request, _creds.ApiKey, model.Trim(), onDelta, ct);
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            return ActiveClient().ListModelsAsync(_creds != null ? _creds.ApiKey : null, ct);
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
            bool flag;
            {
                var cp = SettingsManager.Instance.Settings.EndpointConfig(Info.Id);
                // Vision evidence is bound to the exact model+endpoint
                // it was measured on: rotating either (row select, chat
                // menu, pending apply, hand edit) must not carry the
                // flag to a text-only model/host.
                string currentModel = _creds != null
                    ? (_creds.Model ?? "").Trim() : "";
                flag = cp != null && cp.SupportsVision == true &&
                    string.Equals((cp.Model ?? "").Trim(), currentModel,
                        StringComparison.Ordinal) &&
                    string.Equals((cp.BaseUrl ?? "").Trim().TrimEnd('/'),
                        (_baseUrl ?? "").Trim().TrimEnd('/'),
                        StringComparison.OrdinalIgnoreCase);
            }
            return VisionCapability.Effective(Info.Id,
                _creds != null ? _creds.Model : null, flag, false);
        }

        public static bool IsLoopbackEndpoint(string raw)
        {
            Uri uri;
            return Uri.TryCreate(raw, UriKind.Absolute, out uri) && IsLoopbackEndpoint(uri);
        }

        private static bool IsLoopbackEndpoint(Uri uri)
        {
            return uri != null &&
                EndpointPolicy.Classify(uri.Host) == EndpointClass.Loopback;
        }

        private static Uri ValidateEndpoint(string raw)
        {
            Uri parsed;
            EndpointClass endpointClass;
            EndpointError error;
            if (!EndpointPolicy.TryValidateCustomEndpoint(raw, out parsed, out endpointClass, out error))
            {
                string key;
                switch (error)
                {
                    case EndpointError.Empty: key = "S.Security.EndpointEmpty"; break;
                    case EndpointError.MetadataBlocked: key = "S.Security.EndpointMetadata"; break;
                    case EndpointError.HttpsRequired: key = "S.Security.EndpointHttps"; break;
                    case EndpointError.EmbeddedSecret: key = "S.Security.EndpointSecret"; break;
                    default: key = "S.Security.EndpointInvalid"; break;
                }
                throw OmnixException.Provider(Localization.Strings.T(key));
            }
            return parsed;
        }

        /// <summary>Mode-aware normalization used by Configure: only the
        /// selected dialect's suffixes are stripped and a bare host gets
        /// that dialect's version segment (ProviderProtocol).</summary>
        public static string NormalizeBaseUrl(string raw, CustomApiMode mode)
        {
            var parsed = ValidateEndpoint(raw);
            return ProviderProtocol.NormalizeBaseUrlForMode(
                parsed.GetLeftPart(UriPartial.Path), mode);
        }

        public static string NormalizeBaseUrl(string raw)
        {
            var parsed = ValidateEndpoint(raw);
            string value = parsed.GetLeftPart(UriPartial.Path).TrimEnd('/');
            // A pasted Gemini generate URL (.../v1beta/models/<id>:generateContent)
            // must reduce to .../v1beta, or ChatEndpoint re-adds /models/<id>
            // and the request 404s on a doubled path.
            foreach (string verb in new[] { ":streamGenerateContent", ":generateContent" })
            {
                if (value.EndsWith(verb, StringComparison.OrdinalIgnoreCase))
                {
                    int modelsAt = value.LastIndexOf("/models/", StringComparison.OrdinalIgnoreCase);
                    if (modelsAt > 0) return value.Substring(0, modelsAt);
                    return value.Substring(0, value.Length - verb.Length);
                }
            }
            foreach (string suffix in new[] { "/chat/completions", "/messages", "/models" })
            {
                if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return value.Substring(0, value.Length - suffix.Length);
            }
            if (parsed.AbsolutePath == "/") value += "/v1";
            return value;
        }

        private OpenAiCompatibleClient ActiveClient()
        {
            if (string.IsNullOrWhiteSpace(_baseUrl))
            {
                // Same no-fallback rule as Configure: only the
                // credentials this adapter was configured with.
                string raw = _creds != null ? _creds.BaseUrl : null;
                Uri parsed = new Uri(NormalizeBaseUrl(raw, _mode));
                _baseUrl = parsed.AbsoluteUri.TrimEnd('/');
                Info.Kind = IsLoopbackEndpoint(parsed) ? ProviderKind.Local : ProviderKind.Cloud;
            }
            return new OpenAiCompatibleClient(_baseUrl, "Custom", null, false, null, false, _mode);
        }
    }
}
