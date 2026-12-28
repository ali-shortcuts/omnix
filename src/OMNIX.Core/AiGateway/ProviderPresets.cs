using System;
using System.Collections.Generic;
using System.Linq;

namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Cost/access metadata is informational only. Unknown is deliberately zero/default so a
    /// provider can never be mislabeled as free merely because metadata was not initialized.
    /// </summary>
    public enum ProviderAccessProfile
    {
        Unknown = 0,
        LocalNoCost = 1,
        FreeTierAvailable = 2,
        FreeModelsAvailable = 3,
        AccountDependent = 4,
        CustomEndpoint = 5,
        FreeCreditsAvailable = 6
    }

    /// <summary>
    /// One OpenAI-compatible cloud preset. Pure data (no HTTP, no Settings) so the
    /// catalog is unit-tested against mocked provider shapes. Free-tier claims are
    /// dated: providers change quotas, models and card requirements without notice,
    /// so every preset carries the official page OMNIX maintainers checked and the
    /// date they checked it. See docs/PROVIDER_MATRIX.md for the full evidence.
    /// </summary>
    public sealed class ProviderPreset
    {
        public string Id;
        public string DisplayName;
        public string BaseUrl;
        public string WebsiteUrl;
        public string ApiKeyUrl;
        /// <summary>Always empty: no provider gets a preselected
        /// model. Kept for shape compatibility; runtime must never
        /// resolve an empty selection to a default.</summary>
        public string DefaultModel;
        /// <summary>Known free model ids, best first. Live catalogs are reordered to surface these first.</summary>
        public string[] FreeModels;
        public bool RequiresApiKey = true;
        public ProviderAccessProfile AccessProfile;
        public string AccessNotes;
        public string AccessVerificationUrl;
        public string AccessVerifiedUtc;
    }

    public static class ProviderPresets
    {
        public const string VerifiedDate = "2026-12-19";

        /// <summary>
        /// Compatible presets in recommended order for free-first users (including
        /// Afghanistan, where Gemini is not offered and NVIDIA phone verification
        /// excludes Afghan numbers): keyless / no-card generous tiers first,
        /// card-gated trials last. Paid-only relabels (Mistral, Hugging Face,
        /// Cerebras) keep their dedicated adapters in ProviderRegistry.
        /// </summary>
        public static readonly ProviderPreset[] Compatible =
        {
            new ProviderPreset
            {
                Id = "kilo", DisplayName = "Kilo Gateway",
                BaseUrl = "https://ai-gateway.kilo.ai/api/v1",
                WebsiteUrl = "https://kilo.ai/gateway",
                ApiKeyUrl = "https://kilo.ai/gateway",
                DefaultModel = "", // no preselection: user selects detected/Custom
                FreeModels = new[] { "kilo-auto/free" },
                RequiresApiKey = false,
                AccessProfile = ProviderAccessProfile.FreeModelsAvailable,
                AccessNotes = "Free models work with no account or API key (about 200 requests/hour per IP). " +
                    "The free router may send prompts to providers that log them, so do not use it for confidential documents. " +
                    "An optional Kilo key unlocks paid models.",
                AccessVerificationUrl = "https://kilo.ai/docs/gateway",
                AccessVerifiedUtc = VerifiedDate
            },
            new ProviderPreset
            {
                Id = "zai", DisplayName = "Z.ai (GLM)",
                BaseUrl = "https://api.z.ai/api/paas/v4",
                WebsiteUrl = "https://z.ai/",
                ApiKeyUrl = "https://z.ai/manage-apikey/apikey-list",
                DefaultModel = "", // no preselection: user selects detected/Custom
                FreeModels = new[] { "glm-4.7-flash", "glm-4.5-flash", "glm-4.6v-flash" },
                AccessProfile = ProviderAccessProfile.FreeModelsAvailable,
                AccessNotes = "GLM-4.7-Flash, GLM-4.5-Flash and GLM-4.6V-Flash (vision) are listed at $0 on the " +
                    "international Z.ai platform; no credit card. Rate/concurrency limits are per account and not published. " +
                    "Newer GLM models are paid - pick a Flash model above to stay free.",
                AccessVerificationUrl = "https://docs.z.ai/guides/overview/pricing",
                AccessVerifiedUtc = VerifiedDate
            },
            new ProviderPreset
            {
                Id = "cohere", DisplayName = "Cohere",
                BaseUrl = "https://api.cohere.ai/compatibility/v1",
                WebsiteUrl = "https://cohere.com/",
                ApiKeyUrl = "https://dashboard.cohere.com/api-keys",
                DefaultModel = "", // no preselection: user selects detected/Custom
                FreeModels = new[] { "command-a-plus-05-2026" },
                AccessProfile = ProviderAccessProfile.FreeTierAvailable,
                AccessNotes = "Free trial key, no credit card: 1,000 API calls/month and 20 chat requests/minute. " +
                    "Cohere restricts trial keys to evaluation, not production/commercial use.",
                AccessVerificationUrl = "https://docs.cohere.com/docs/rate-limits",
                AccessVerifiedUtc = VerifiedDate
            },
            new ProviderPreset
            {
                Id = "qwen", DisplayName = "Qwen (Alibaba)",
                BaseUrl = "https://dashscope-intl.aliyuncs.com/compatible-mode/v1",
                WebsiteUrl = "https://www.alibabacloud.com/product/modelstudio",
                ApiKeyUrl = "https://modelstudio.console.alibabacloud.com/",
                DefaultModel = "", // no preselection: user selects detected/Custom
                FreeModels = new[] { "qwen3.8-flash", "qwen-flash", "qwen-plus" },
                AccessProfile = ProviderAccessProfile.FreeCreditsAvailable,
                AccessNotes = "New Alibaba Model Studio accounts get a free quota (typically 1M tokens per eligible model, " +
                    "90 days) in the Singapore region only - create the key there. After the quota, billing switches to " +
                    "pay-as-you-go unless you enable Free Quota Only per model in the console.",
                AccessVerificationUrl = "https://www.alibabacloud.com/help/en/model-studio/get-api-key",
                AccessVerifiedUtc = VerifiedDate
            },
            new ProviderPreset
            {
                Id = "sambanova", DisplayName = "SambaNova",
                BaseUrl = "https://api.sambanova.ai/v1",
                WebsiteUrl = "https://sambanova.ai/",
                ApiKeyUrl = "https://cloud.sambanova.ai/",
                DefaultModel = "", // no preselection: user selects detected/Custom
                FreeModels = new[] { "gpt-oss-120b", "gemma-4-31B-it" },
                AccessProfile = ProviderAccessProfile.FreeTierAvailable,
                AccessNotes = "Free tier while no payment method is linked: 20 requests/minute, 20 requests/day and " +
                    "200,000 tokens/day per model. All SambaCloud models are Preview and may be removed at short notice.",
                AccessVerificationUrl = "https://docs.sambanova.ai/docs/en/models/rate-limits",
                AccessVerifiedUtc = VerifiedDate
            },
            new ProviderPreset
            {
                Id = "nvidia", DisplayName = "NVIDIA",
                BaseUrl = "https://integrate.api.nvidia.com/v1",
                WebsiteUrl = "https://build.nvidia.com/",
                ApiKeyUrl = "https://build.nvidia.com/",
                DefaultModel = "", // no preselection: user selects detected/Custom
                FreeModels = new string[0],
                AccessProfile = ProviderAccessProfile.FreeTierAvailable,
                AccessNotes = "Free prototyping endpoints (about 40 requests/minute, no card, no per-token billing); " +
                    "NVIDIA terms allow testing/evaluation, not production, and prompts may be recorded. Account phone " +
                    "verification excludes some countries, including Afghanistan. Load models to copy a current free-endpoint id.",
                AccessVerificationUrl = "https://build.nvidia.com/",
                AccessVerifiedUtc = VerifiedDate
            },
            new ProviderPreset
            {
                Id = "siliconflow", DisplayName = "SiliconFlow",
                BaseUrl = "https://api.siliconflow.com/v1",
                WebsiteUrl = "https://www.siliconflow.com/",
                ApiKeyUrl = "https://cloud.siliconflow.com/",
                DefaultModel = "", // no preselection: user selects detected/Custom
                FreeModels = new[] { "deepseek-ai/DeepSeek-V4-Flash", "Qwen/Qwen3.6-35B-A3B" },
                AccessProfile = ProviderAccessProfile.FreeModelsAvailable,
                AccessNotes = "Selected models are free with fixed rate limits and new accounts may receive a small " +
                    "credit; most of the catalog is paid. Check the model price in the console before use - " +
                    "unverified accounts have reported payment-required errors on some free models.",
                AccessVerificationUrl = "https://docs.siliconflow.com/en/userguide/rate-limits/rate-limit-and-upgradation",
                AccessVerifiedUtc = VerifiedDate
            }
        };

        public static ProviderPreset Get(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            id = id.Trim();
            return Compatible.FirstOrDefault(p =>
                string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Live catalog with known free models first (preset order), then the rest in
        /// catalog order. Free ids missing from the live catalog are NOT invented here:
        /// a stale free id must fail visibly, not silently route to a paid model.
        /// </summary>
        /// <summary>Catalog id that declares itself free: ":free" variant
        /// or "*/free" router alias. Deliberately narrow — a paid id that
        /// merely contains "free" ("freedom-70b") must not jump the queue
        /// and surprise the user with a bill.</summary>
        public static bool IsFreeModelId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            string value = id.Trim();
            return value.EndsWith(":free", StringComparison.OrdinalIgnoreCase) ||
                   value.EndsWith("/free", StringComparison.OrdinalIgnoreCase);
        }

        public static List<string> OrderModels(ProviderPreset preset, IEnumerable<string> liveModels)
        {
            var live = new List<string>();
            // Ordinal: model ids are case-sensitive on several
            // providers; case-insensitive dedupe silently hid one of
            // two distinct catalog models from Settings.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (liveModels != null)
                foreach (string raw in liveModels)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string id = raw.Trim();
                    if (seen.Add(id)) live.Add(id);
                }
            var free = new List<string>();
            var freeSet = new HashSet<string>(StringComparer.Ordinal);
            if (preset != null && preset.FreeModels != null)
                foreach (string raw in preset.FreeModels)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string wanted = raw.Trim();
                    // Exact case only: ids are case-sensitive, a
                    // case-variant is a different (possibly paid)
                    // model and must not be promoted as known-free.
                    string match = live.FirstOrDefault(x =>
                            string.Equals(x, wanted, StringComparison.Ordinal));
                    if (match != null && freeSet.Add(match)) free.Add(match);
                }
            // Free-first beyond the maintained list: catalog ids that
            // declare themselves free (":free" variants, "*/free"
            // routers) rank ahead of paid ids, stable in catalog order,
            // so a newly added free model is never buried under paid
            // ones just because the preset list predates it. Nothing is
            // invented or dropped — this is ordering only.
            var markedFree = live.Where(x => !freeSet.Contains(x) && IsFreeModelId(x)).ToList();
            foreach (string id in markedFree) freeSet.Add(id);
            return free.Concat(markedFree)
                       .Concat(live.Where(x => !freeSet.Contains(x))).ToList();
        }
    }
}
