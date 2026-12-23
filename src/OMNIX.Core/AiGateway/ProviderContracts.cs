using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;

namespace OMNIX.Core.AiGateway
{
    public enum ProviderKind
    {
        Local,
        Cloud
    }

    public enum VisionSupport
    {
        No,
        Yes,
        DependsOnModel
    }

    public sealed class ProviderInfo
    {
        public override string ToString() { return DisplayName ?? Id ?? ""; }
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public ProviderKind Kind { get; set; }
        public VisionSupport Vision { get; set; }
        public string DefaultModel { get; set; }
        public bool RequiresApiKey { get; set; }
        public string Notes { get; set; }
        public ProviderAccessProfile AccessProfile { get; set; }
        public string AccessNotes { get; set; }
        public string OfficialWebsiteUrl { get; set; }
        public string ApiKeyUrl { get; set; }

        /// <summary>
        /// UTC calendar date when OMNIX maintainers last checked AccessProfile/AccessNotes against
        /// an official provider page. This is deliberately visible in Settings because cloud
        /// pricing/free-tier rules can change without an OMNIX binary update.
        /// </summary>
        public string AccessVerifiedUtc { get; set; }

        /// <summary>Official source used for the current access/free-tier classification.</summary>
        public string AccessVerificationUrl { get; set; }
    }

    /// <summary>
    /// Single vision-routing entry point for every adapter: user Settings
    /// override &gt; adapter/catalog flag &gt; known-model table
    /// (Tools.VisualLoop, dated) &gt; unknown = no vision. Adapters pass
    /// their own evidence as flags; routing logic stays pure and tested.
    /// </summary>
    public static class VisionCapability
    {
        public static bool Effective(string providerId, string model,
            bool providerFlagVision, bool providerFlagNoVision)
        {
            try
            {
                return Tools.VisualLoop.RouteVision(
                    Settings.SettingsManager.Instance.Settings.VisionOverride,
                    providerId, model, providerFlagVision, providerFlagNoVision)
                    .SupportsVision;
            }
            catch { return providerFlagVision; }
        }
    }

    public interface IProviderAdapter
    {
        ProviderInfo Info { get; }
        void Configure(ProviderCredentials credentials);
        Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct);
        Task<bool> TestConnectionAsync(CancellationToken ct);
        Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct);
        bool SupportsVisionNow();
    }

    /// <summary>
    /// Maps provider HTTP failures to OMNIX categories without copying the provider response body
    /// into exceptions, UI diagnostics or logs. Provider bodies are untrusted and may echo Office
    /// document text, prompts, model output, account identifiers or secrets. They are inspected only
    /// in-memory for a small number of deterministic routing signatures and then discarded.
    /// </summary>
    public static class HttpStatusMapper
    {
        private const int MaxDetectionBodyChars = 16 * 1024;

        public static OmnixException Map(int statusCode, string body, string providerName, int? retryAfterSeconds = null)
        {
            string detectionBody = body ?? string.Empty;
            if (detectionBody.Length > MaxDetectionBodyChars)
                detectionBody = detectionBody.Substring(0, MaxDetectionBodyChars);

            string provider = SafeProviderName(providerName);

            if (string.Equals(provider, "OpenRouter", StringComparison.OrdinalIgnoreCase) &&
                (detectionBody.IndexOf("No endpoints available matching your guardrail restrictions and data policy", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 detectionBody.IndexOf("openrouter.ai/settings/privacy", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return OmnixException.PrivacyBlocked(
                    Diagnostic(provider, statusCode, "data_policy_no_eligible_endpoint") +
                    "; settings=https://openrouter.ai/settings/privacy");
            }

            // A 400/422 that blames the native tool declarations gets its
            // own category: it is the only rejection that earns the
            // text-protocol resend (ProviderProtocol fallback narrowing).
            // The body itself is never copied into the diagnostic.
            if (ProviderProtocol.LooksLikeNativeToolRejection(statusCode, detectionBody))
                return OmnixException.Provider(
                    Diagnostic(provider, statusCode, "native_tools_unsupported"));

            if (ProviderProtocol.LooksLikeMaxTokensRejection(statusCode, detectionBody))
                return OmnixException.Provider(
                    Diagnostic(provider, statusCode, "max_tokens_unsupported"));

            switch (statusCode)
            {
                case 401:
                    return OmnixException.Auth(Diagnostic(provider, statusCode, "authentication_failed"));
                case 403:
                    return OmnixException.Auth(Diagnostic(provider, statusCode, "access_forbidden"));
                case 404:
                    return OmnixException.Model(Diagnostic(provider, statusCode, "model_or_endpoint_not_found"));
                case 408:
                // 504/524: the upstream may still be processing (and
                // billing) the original heavy request; resending it as
                // provider_unavailable duplicated counted attempts,
                // exactly what the 408 timeout policy forbids.
                case 504:
                case 524:
                    return OmnixException.Timeout(Diagnostic(provider, statusCode, "provider_timeout"));
                case 409:
                    return OmnixException.Provider(Diagnostic(provider, statusCode, "provider_conflict"));
                case 413:
                    return OmnixException.Provider(Diagnostic(provider, statusCode, "request_too_large"));
                case 400:
                case 422:
                    return OmnixException.Provider(Diagnostic(provider, statusCode, "request_rejected"));
                case 301:
                case 302:
                case 303:
                case 307:
                case 308:
                    // Redirects are never followed (the API key must not
                    // leave the configured origin); name that plainly
                    // instead of a generic provider error so a wrong
                    // http:// or moved endpoint is diagnosable.
                    return OmnixException.Provider(Diagnostic(provider, statusCode, "redirect_not_followed"));
                case 402:
                    return OmnixException.PaymentRequired(
                        Diagnostic(provider, statusCode, "payment_required"), UiLanguage());
                case 429:
                    string rateLimit = Diagnostic(provider, statusCode, "rate_limit_or_quota");
                    // Header wins; several free gateways send Retry-After
                    // only inside the error body. The numeric value is
                    // extracted, the body itself is still discarded.
                    int? effectiveRetryAfter = retryAfterSeconds.HasValue && retryAfterSeconds.Value >= 0
                        ? Math.Min(retryAfterSeconds.Value, 3600)
                        : ProviderProtocol.BodyRetryAfterSeconds(detectionBody);
                    if (effectiveRetryAfter.HasValue)
                        rateLimit += "; retry_after_seconds=" + effectiveRetryAfter.Value;
                    return OmnixException.RateLimit(rateLimit, UiLanguage());
                default:
                    // Every 5xx (incl. Anthropic 529 overloaded and
                    // Cloudflare 52x) is provider_unavailable; a
                    // Retry-After it carried is preserved so RetryPolicy
                    // honors it instead of resending into the overload.
                    string category = ProviderProtocol.CategoryForHttpStatus(statusCode);
                    string diagnostic = Diagnostic(provider, statusCode, category);
                    if (category == "provider_unavailable")
                    {
                        // Distinct name: switch-case locals share the
                        // switch scope, so reusing the 429 case's
                        // effectiveRetryAfter here is CS0136.
                        int? unavailableRetryAfter = retryAfterSeconds.HasValue && retryAfterSeconds.Value >= 0
                            ? retryAfterSeconds
                            : ProviderProtocol.BodyRetryAfterSeconds(detectionBody);
                        if (unavailableRetryAfter.HasValue)
                            diagnostic += "; retry_after_seconds=" + unavailableRetryAfter.Value;
                    }
                    return OmnixException.Provider(diagnostic);
            }
        }

        private static string UiLanguage()
        {
            try { return Settings.SettingsManager.Instance.Settings.UiLanguage; }
            catch { return "en"; }
        }

        private static string Diagnostic(string provider, int statusCode, string category)
        {
            return "Provider=" + provider + "; HTTP=" + statusCode + "; category=" + category +
                   "; provider_response_body=REDACTED";
        }

        private static string SafeProviderName(string providerName)
        {
            if (string.IsNullOrWhiteSpace(providerName)) return "UnknownProvider";
            string value = providerName.Trim();
            var chars = new char[Math.Min(80, value.Length)];
            int written = 0;
            for (int i = 0; i < value.Length && written < chars.Length; i++)
            {
                char c = value[i];
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '.')
                    chars[written++] = c;
            }
            if (written == 0) return "UnknownProvider";
            return new string(chars, 0, written);
        }
    }
}
