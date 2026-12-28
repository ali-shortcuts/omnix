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
        // One immutable snapshot swapped by a single volatile write:
        // separate creds/mode/baseUrl fields let a concurrent
        // Configure pair one endpoint's key/model with another's URL.
        private sealed class Snapshot
        {
            public readonly ProviderCredentials Creds;
            public readonly string BaseUrl;
            public readonly CustomApiMode Mode;
            // Kind/AccessNotes ride the snapshot: mutating the shared
            // Info before publishing let PrivacyGate read Local while
            // the send still used the previous cloud snapshot (or
            // Cloud over a loopback send). Info is never mutated
            // after publication; Configure clones it instead.
            public readonly ProviderInfo Info;
            public Snapshot(ProviderCredentials creds, string baseUrl,
                CustomApiMode mode, ProviderInfo info)
            {
                Creds = creds;
                BaseUrl = baseUrl;
                Mode = mode;
                Info = info;
            }
        }
        private volatile Snapshot _snapshot;
        private volatile ProviderInfo _baseInfo;

        public CustomOpenAiCompatibleAdapter(string id = "custom")
        {
            _baseInfo = new ProviderInfo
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

        public ProviderInfo Info
        {
            get
            {
                Snapshot snapshot = _snapshot;
                return snapshot != null && snapshot.Info != null
                    ? snapshot.Info : _baseInfo;
            }
        }

        private ProviderInfo CloneInfo(ProviderKind kind, string notes)
        {
            ProviderInfo source = Info;
            return new ProviderInfo
            {
                Id = source.Id,
                DisplayName = source.DisplayName,
                Kind = kind,
                Vision = source.Vision,
                DefaultModel = source.DefaultModel,
                RequiresApiKey = source.RequiresApiKey,
                Notes = source.Notes,
                AccessProfile = source.AccessProfile,
                AccessNotes = notes ?? source.AccessNotes,
                OfficialWebsiteUrl = source.OfficialWebsiteUrl,
                ApiKeyUrl = source.ApiKeyUrl,
                AccessVerificationUrl = source.AccessVerificationUrl,
                AccessVerifiedUtc = source.AccessVerifiedUtc
            };
        }

        public void Configure(ProviderCredentials credentials)
        {
            // Validate into locals first: a rejected endpoint must not leave
            // new credentials/mode paired with the previous endpoint, or a
            // later SendAsync would ship key+document to the stale URL.
            var creds = credentials ?? new ProviderCredentials();
            string url = creds.BaseUrl;
            var cp = SettingsManager.Instance.Settings.EndpointConfig(Info.Id);
            // No saved-endpoint fallback for an empty URL: a transient
            // probe with the URL box cleared kept the typed key and
            // sent it to the previously saved endpoint. Empty fails
            // closed in ValidateEndpoint; normal sends always carry
            // the saved URL explicitly via BuildCredentials.

            var mode = ProviderProtocol.ParseMode(
                !string.IsNullOrWhiteSpace(creds.ApiType) ? creds.ApiType
                : cp != null ? cp.ApiType : null);
            Uri parsed = new Uri(NormalizeBaseUrl(url, mode));
            string baseUrl = parsed.AbsoluteUri.TrimEnd('/');
            var kind = IsLoopbackEndpoint(parsed) ? ProviderKind.Local : ProviderKind.Cloud;
            string notes = kind == ProviderKind.Local
                ? "Loopback custom endpoint: treated as Local AI; request data stays on this PC unless that local server forwards it elsewhere."
                : EndpointPolicy.Classify(parsed.Host) == EndpointClass.PrivateLan
                    ? "Private-LAN custom endpoint: data goes to that LAN server (clear-text HTTP allowed only because you configured it); OMNIX cloud privacy rules apply."
                    : "Remote HTTPS custom endpoint: treated as Cloud; OMNIX cloud privacy rules apply. Cost, retention and limits are defined by the endpoint owner.";

            // No saved-model fallback either: a transient probe
            // with the model box cleared must not silently send
            // under the saved model (same rule as the URL above).

            _snapshot = new Snapshot(creds, baseUrl, mode,
                CloneInfo(kind, notes));
        }

        public Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            Snapshot snapshot = _snapshot;
            string model = snapshot != null && snapshot.Creds != null
                ? snapshot.Creds.Model : null;
            if (string.IsNullOrWhiteSpace(model))
                throw OmnixException.Model("Select or enter a model ID for the custom provider first.");
            return ActiveClient(snapshot).SendAsync(request,
                snapshot.Creds.ApiKey, model.Trim(), onDelta, ct);
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            Snapshot snapshot = _snapshot;
            return ActiveClient(snapshot).ListModelsAsync(
                snapshot != null && snapshot.Creds != null
                    ? snapshot.Creds.ApiKey : null, ct);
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
                // Evidence is for the probed model only: a model change
                // via menu/pending/other host left SupportsVision=true
                // claiming vision for an unprobed model.
                Snapshot snapshot = _snapshot;
                flag = cp != null && cp.SupportsVision == true &&
                    snapshot != null && snapshot.Creds != null &&
                    string.Equals((cp.Model ?? "").Trim(),
                        (snapshot.Creds.Model ?? "").Trim(),
                        StringComparison.Ordinal) &&
                    string.Equals((cp.BaseUrl ?? "").Trim().TrimEnd('/'),
                        (snapshot.BaseUrl ?? "").Trim().TrimEnd('/'),
                        StringComparison.OrdinalIgnoreCase);
            }
            Snapshot current = _snapshot;
            return VisionCapability.Effective(Info.Id,
                current != null && current.Creds != null
                    ? current.Creds.Model : null, flag, false);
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

        private OpenAiCompatibleClient ActiveClient(Snapshot snapshot)
        {
            if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.BaseUrl))
            {
                var cp = SettingsManager.Instance.Settings.EndpointConfig(Info.Id);
                ProviderCredentials creds = snapshot != null
                    ? snapshot.Creds : null;
                string raw = creds != null ? creds.BaseUrl : null;
                // Same fail-closed rule as Configure: never pair a
                // typed key with the saved endpoint on an empty URL.
                CustomApiMode mode = snapshot != null
                    ? snapshot.Mode : CustomApiMode.OpenAi;
                if ((creds == null || string.IsNullOrWhiteSpace(creds.ApiType)) && cp != null)
                    mode = ProviderProtocol.ParseMode(cp.ApiType);
                Uri parsed = new Uri(NormalizeBaseUrl(raw, mode));
                string baseUrl = parsed.AbsoluteUri.TrimEnd('/');
                var kind = IsLoopbackEndpoint(parsed)
                    ? ProviderKind.Local : ProviderKind.Cloud;
                snapshot = new Snapshot(creds, baseUrl, mode,
                    CloneInfo(kind, null));
                // Publish only if no Configure raced us meanwhile;
                // if it did, send with the winner so the endpoint
                // and the published Kind always describe one state.
                Snapshot winner = System.Threading.Interlocked
                    .CompareExchange(ref _snapshot, snapshot, null);
                if (winner != null) snapshot = winner;
            }
            return new OpenAiCompatibleClient(snapshot.BaseUrl, "Custom",
                null, false, null, false, snapshot.Mode);
        }
    }
}
