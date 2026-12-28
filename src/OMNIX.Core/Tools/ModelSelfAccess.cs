using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

namespace OMNIX.Core.Tools
{
    /// <summary>Governed model self-access: inspect tools/settings and
    /// propose validated settings changes. Secrets are never returned or
    /// accepted; provider/model changes are pending until next request.</summary>
    public static class ModelSelfAccess
    {
        public static readonly string[] ProviderIds =
        {
            "kilo","zai","groq","openrouter","cloudflare","cohere","qwen",
            "sambanova","gemini","nvidia","siliconflow","cerebras","mistral",
            "huggingface","custom","agentrouter","ollama","lmstudio"
        };

        private static readonly HashSet<string> AllowedFields =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "providerId","model","language","agentMode","speed","theme",
                "privacy","teachingMode","visionOverride","businessLocale","skillId"
            };

        public sealed class Change
        {
            public string ProviderId;
            public string Model;
            public string Language;
            public string AgentMode;
            public string Speed;
            public string Theme;
            public string Privacy;
            public bool? TeachingMode;
            public string VisionOverride;
            public string BusinessLocale;
            public string SkillId;
            public bool HasSkill;
            public List<string> Fields = new List<string>();
            public List<string> LinesEn = new List<string>();
            public List<string> LinesFa = new List<string>();
        }

        public static string ListTools(string query)
        {
            query = (query ?? "").Trim();
            var lines = new List<string>();
            foreach (string name in ToolNames.AllWhitelisted)
            {
                string description = ToolSchemas.DescriptionOf(name);
                if (query.Length > 0 &&
                    name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                    description.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                lines.Add(name + " [" +
                    (ToolNames.IsWriteTool(name) ? "write/confirmation-governed" : "read") +
                    "] — " + description);
            }
            return "OMNIX tools (" + lines.Count + "):\n" +
                   string.Join("\n", lines.ToArray());
        }

        public static string ReadSettings(OmnixSettings settings,
            Func<string, bool> hasApiKey, string host, string pinnedSkillId)
        {
            settings = settings ?? OmnixSettings.CreateDefaults();
            var root = new JObject
            {
                ["providerId"] = SafeValue(settings.SelectedProviderId),
                ["model"] = SafeValue(CurrentModel(settings)),
                ["pendingProviderId"] = SafeValue(settings.PendingProviderId),
                ["pendingModel"] = SafeValue(settings.PendingModel),
                ["language"] = SafeValue(settings.UiLanguage ?? "en"),
                ["agentMode"] = AgentModePolicy.DisplayName(settings.AgentMode, false),
                ["speed"] = SpeedName(settings.ExecutionStepDelayMs),
                ["executionStepDelayMs"] = settings.ExecutionStepDelayMs,
                ["theme"] = settings.Theme.ToString(),
                ["privacy"] = settings.Privacy.ToString(),
                ["teachingMode"] = settings.ExecutionTeachingMode,
                ["visionOverride"] = settings.VisionOverride.ToString(),
                ["businessLocale"] = SafeValue(settings.BusinessLocale),
                ["pinnedSkillId"] = string.IsNullOrEmpty(
                    SafeValue(pinnedSkillId))
                    ? "auto" : SafeValue(pinnedSkillId),
                ["apiKeys"] = "never exposed; only configured=true/false below"
            };
            var providers = new JArray();
            foreach (string id in ProviderIds)
            {
                string model = null;
                if (settings.Models != null) settings.Models.TryGetValue(id, out model);
                providers.Add(new JObject
                {
                    ["id"] = id,
                    ["selected"] = string.Equals(id, settings.SelectedProviderId,
                        StringComparison.OrdinalIgnoreCase),
                    ["model"] = SafeValue(model),
                    ["apiKeyConfigured"] = hasApiKey != null && SafeHasKey(hasApiKey, id)
                });
            }
            root["providers"] = providers;
            var skills = new JArray();
            try
            {
                var hostKind = Agent.SkillPackParser.ParseHost(host ?? "");
                foreach (var pack in Agent.Skills.Packs.Where(p =>
                    p.Host == Agent.SkillHost.Any || p.Host == hostKind))
                    skills.Add(new JObject
                    {
                        ["id"] = pack.Id,
                        ["name"] = pack.TitleEn ?? pack.Id,
                        ["version"] = pack.DisplayVersion,
                        ["pinned"] = string.Equals(pack.Id, pinnedSkillId,
                            StringComparison.OrdinalIgnoreCase)
                    });
            }
            catch { }
            root["skills"] = skills;
            root["tools"] = new JArray(ToolNames.AllWhitelisted.ToArray());
            return root.ToString(Newtonsoft.Json.Formatting.None);
        }

        /// A key pasted into the model/locale field must not leak to
        /// the provider through read_omnix_settings: values the log
        /// redactor would mask are reported as redacted, never raw.
        public static string SafeValue(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string redacted = LogRedactor.Redact(value);
            return string.Equals(redacted, value, StringComparison.Ordinal)
                ? value
                : "<redacted: value looks like an API key>";
        }

        private static bool SafeHasKey(Func<string, bool> hasApiKey, string id)
        {
            try { return hasApiKey(id); } catch { return false; }
        }

        public static string CurrentModel(OmnixSettings settings)
        {
            if (settings == null) return "";
            string model = null;
            if (settings.Models != null && settings.SelectedProviderId != null)
                settings.Models.TryGetValue(settings.SelectedProviderId, out model);
            return model ?? "";
        }

        public static string SpeedName(int delayMs)
        {
            if (delayMs >= 500) return "Slow";
            if (delayMs >= 175) return "Normal";
            if (delayMs >= 50) return "Fast";
            return "Instant";
        }

        public static int SpeedDelay(string speed)
        {
            switch ((speed ?? "").Trim().ToLowerInvariant())
            {
                case "slow": return 700;
                case "normal": return 250;
                case "fast": return 100;
                case "instant": return 0;
                default: return -1;
            }
        }

        public static Change Parse(string argumentsJson, OmnixSettings settings,
            string host, out string error)
        {
            error = null;
            settings = settings ?? OmnixSettings.CreateDefaults();
            JObject root;
            try { root = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}"); }
            catch { error = "update_omnix_settings arguments must be one JSON object."; return null; }
            // Structural shapes are the same change:
            // {"changes":{"value":{...}}} and field
            // values as {value:x}/[x]/{name:x} were
            // rejected, so a model tightening to Ask
            // silently did nothing.
            var changes = UnwrapObject(root["changes"]) ??
                UnwrapObject(root) ?? root;
            var change = new Change();
            foreach (var property in changes.Properties())
            {
                string field = property.Name;
                if (field.IndexOf("key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    field.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    field.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    field.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    error = "Secrets/API keys can never be read or changed by the model. " +
                            "The user enters them only in Settings.";
                    return null;
                }
                if (!AllowedFields.Contains(field))
                {
                    error = "Unknown settings field '" + field + "'. Allowed: " +
                            string.Join(", ", AllowedFields.OrderBy(x => x).ToArray()) + ".";
                    return null;
                }
                change.Fields.Add(field);
                JToken unwrapped = UnwrapToken(property.Value);
                string value = unwrapped != null &&
                    unwrapped.Type == JTokenType.String
                    ? ((string)unwrapped).Trim() : null;
                switch (field)
                {
                    case "providerId":
                        change.ProviderId = ProviderIds.FirstOrDefault(id =>
                            string.Equals(id, value, StringComparison.OrdinalIgnoreCase));
                        if (change.ProviderId == null)
                        { error = "Unknown providerId. Call read_omnix_settings for exact ids."; return null; }
                        AddLine(change, "Provider (next request): " +
                            SafeValue(settings.SelectedProviderId) + " → " + change.ProviderId,
                            "ارائه‌دهنده (درخواست بعدی): " + SafeValue(settings.SelectedProviderId) +
                            " ← " + change.ProviderId);
                        break;
                    case "model":
                        if (!ValidModel(value))
                        { error = "model must be 1-512 visible characters."; return null; }
                        change.Model = value;
                        AddLine(change, "Model (next request): " + SafeValue(CurrentModel(settings)) +
                            " → " + value, "مدل (درخواست بعدی): " + value);
                        break;
                    case "language":
                        change.Language = CanonicalLanguage(value);
                        if (change.Language == null)
                        { error = "language must be fa or en."; return null; }
                        AddLine(change, "Language: " + SafeValue(settings.UiLanguage) + " → " + value,
                            "زبان: " + value);
                        break;
                    case "agentMode":
                        change.AgentMode = Canonical(value, "Ask", "Plan",
                            "Full access", "Edit");
                        if (change.AgentMode == null)
                        { error = "agentMode must be Ask, Plan or Full access."; return null; }
                        // Legacy "Edit" input displays as Full access.
                        string modeName = AgentModePolicy.DisplayName(
                            AgentModePolicy.Parse(change.AgentMode), false);
                        string modeNameFa = AgentModePolicy.DisplayName(
                            AgentModePolicy.Parse(change.AgentMode), true);
                        bool modeLoosens = AgentModePolicy.WriteRank(
                                AgentModePolicy.Parse(change.AgentMode)) >
                            AgentModePolicy.WriteRank(settings.AgentMode);
                        AddLine(change, "Mode" +
                            (modeLoosens ? " (next request)" : "") + ": " +
                            AgentModePolicy.DisplayName(settings.AgentMode, false) +
                            " → " + modeName,
                            "حالت" + (modeLoosens ? " (درخواست بعدی)" : "") +
                            ": " + AgentModePolicy.DisplayName(
                                settings.AgentMode, true) + " ← " + modeNameFa);
                        break;
                    case "speed":
                        change.Speed = Canonical(value, "Slow", "Normal", "Fast", "Instant");
                        if (change.Speed == null)
                        { error = "speed must be Slow, Normal, Fast or Instant (build display pace)."; return null; }
                        AddLine(change, "Build speed: " + SpeedName(settings.ExecutionStepDelayMs) +
                            " → " + change.Speed, "سرعت ساخت: " + change.Speed);
                        break;
                    case "theme":
                        change.Theme = Canonical(value, "System", "Light", "Dark");
                        if (change.Theme == null)
                        { error = "theme must be System, Light or Dark."; return null; }
                        AddLine(change, "Theme: " + settings.Theme + " → " + change.Theme,
                            "ظاهر: " + change.Theme);
                        break;
                    case "privacy":
                        change.Privacy = Canonical(value,
                            "LocalOnly", "CloudAllowed", "AskBeforeSending");
                        if (change.Privacy == null)
                        { error = "privacy must be LocalOnly, CloudAllowed or AskBeforeSending."; return null; }
                        bool privacyLoosens = PrivacyLooseness(
                                (PrivacyMode)Enum.Parse(typeof(PrivacyMode),
                                    change.Privacy)) >
                            PrivacyLooseness(settings.Privacy);
                        AddLine(change, "Privacy" +
                            (privacyLoosens ? " (next request)" : "") + ": " +
                            settings.Privacy + " → " + change.Privacy,
                            "حریم خصوصی" +
                            (privacyLoosens ? " (درخواست بعدی)" : "") +
                            ": " + change.Privacy);
                        break;
                    case "teachingMode":
                        if (unwrapped == null ||
                            unwrapped.Type != JTokenType.Boolean)
                        { error = "teachingMode must be true or false."; return null; }
                        change.TeachingMode = (bool)unwrapped;
                        AddLine(change, "Teaching mode: " + change.TeachingMode,
                            "حالت آموزشی: " + change.TeachingMode);
                        break;
                    case "visionOverride":
                        change.VisionOverride = Canonical(value, "Auto", "Yes", "No");
                        if (change.VisionOverride == null)
                        { error = "visionOverride must be Auto, Yes or No."; return null; }
                        AddLine(change, "Vision: " + settings.VisionOverride +
                            " → " + change.VisionOverride, "بینایی: " + change.VisionOverride);
                        break;
                    case "businessLocale":
                        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 ||
                            value.Any(char.IsControl) ||
                            HasBidiControl(value) ||
                            SafeValue(value) != value)
                        { error = "businessLocale must be 1-200 visible characters."; return null; }
                        change.BusinessLocale = value;
                        AddLine(change, "Business locale: " + value,
                            "محل کسب‌وکار: " + value);
                        break;
                    case "skillId":
                        change.HasSkill = true;
                        if (string.Equals(value, "auto", StringComparison.OrdinalIgnoreCase))
                        {
                            change.SkillId = null;
                            AddLine(change, "Skill: Auto", "مهارت: خودکار");
                        }
                        else
                        {
                            var pack = Agent.SkillPicker.Resolve(Agent.Skills.Packs,
                                Agent.SkillPackParser.ParseHost(host ?? ""), value);
                            if (pack == null)
                            { error = "Unknown/host-incompatible skillId. Call read_omnix_settings."; return null; }
                            change.SkillId = pack.Id;
                            AddLine(change, "Skill: " + pack.Id, "مهارت: " + pack.Id);
                        }
                        break;
                }
            }
            if (change.Fields.Count == 0)
            { error = "No settings change supplied."; return null; }
            return change;
        }

        private static JToken UnwrapToken(JToken token)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                var array = token as JArray;
                if (array != null && array.Count == 1)
                { token = array[0]; continue; }
                var obj = token as JObject;
                if (obj == null) break;
                if (obj["value"] != null)
                { token = obj["value"]; continue; }
                if (obj.Count == 1 &&
                    (obj["name"] != null || obj["mode"] != null))
                { token = obj["name"] ?? obj["mode"]; continue; }
                break;
            }
            return token;
        }

        private static JObject UnwrapObject(JToken token)
        {
            return UnwrapToken(token) as JObject;
        }

        private static void AddLine(Change change, string en, string fa)
        {
            change.LinesEn.Add(en);
            change.LinesFa.Add(fa);
        }

        private static string Canonical(string value, params string[] allowed)
        {
            return allowed.FirstOrDefault(x =>
                string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
        }

        private static string CanonicalLanguage(string value)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            if (v == "fa" || v.StartsWith("fa-") ||
                v.StartsWith("fa_")) return "fa";
            if (v == "en" || v.StartsWith("en-") ||
                v.StartsWith("en_")) return "en";
            return null;
        }

        // Bidi/format controls spoof prompt/UI text (locale and model
        // ride the prompt); ZWNJ/ZWJ stay (real Persian orthography).
        private static bool HasBidiControl(string value)
        {
            if (value == null) return false;
            foreach (char c in value)
                if ((c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    c == '\u2060' || c == '\uFEFF' ||
                    c == '\u061C' || c == '\u200E' || c == '\u200F')
                    return true;
            return false;
        }

        private static bool ValidModel(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value.Length <= 512 &&
                   !value.Any(char.IsControl) &&
                   !HasBidiControl(value) &&
                   SafeValue(value) == value;
        }

        public static void Apply(Change change, OmnixSettings settings,
            Action<string> setSkill)
        {
            if (change == null || settings == null) return;
            if (settings.Models == null)
                settings.Models = new Dictionary<string, string>();
            if (settings.SavedModels == null)
                settings.SavedModels = new Dictionary<string, List<string>>();
            if (change.ProviderId != null || change.Model != null)
            {
                // Never switch provider/model mid-request or mid-write:
                // AiGateway applies pending at the next request start.
                // A model-only change after a pending provider switch
                // belongs to the PENDING provider: resetting to the
                // selected provider leaked the model onto the wrong
                // provider. A provider-only change clears any pending
                // model (it was chosen for the previous provider).
                settings.PendingProviderId = change.ProviderId ??
                    (!string.IsNullOrWhiteSpace(settings.PendingProviderId)
                        ? settings.PendingProviderId
                        : settings.SelectedProviderId);
                settings.PendingModel = change.Model;
                settings.PendingProviderFrom = settings.SelectedProviderId;
                string fromModel;
                settings.PendingModelFrom =
                    settings.SelectedProviderId != null &&
                    settings.Models.TryGetValue(
                        settings.SelectedProviderId, out fromModel)
                        ? fromModel : null;
            }
            if (change.Language != null) settings.UiLanguage = change.Language;
            if (change.AgentMode != null)
            {
                AgentMode targetMode = AgentModePolicy.Parse(change.AgentMode);
                if (AgentModePolicy.WriteRank(targetMode) >
                    AgentModePolicy.WriteRank(settings.AgentMode))
                {
                    // Loosening defers to next request (like provider):
                    // applying now would auto-apply this request's
                    // later writes / unblock tools the user started
                    // this request without.
                    settings.PendingAgentMode = targetMode.ToString();
                    settings.PendingAgentModeFrom = settings.AgentMode.ToString();
                }
                else
                {
                    settings.AgentMode = targetMode;
                    settings.PendingAgentMode = null;
                    settings.PendingAgentModeFrom = null;
                }
            }
            if (change.Speed != null)
                settings.ExecutionStepDelayMs = SpeedDelay(change.Speed);
            if (change.Theme != null)
                settings.Theme = (ThemeMode)Enum.Parse(typeof(ThemeMode), change.Theme);
            if (change.Privacy != null)
            {
                PrivacyMode targetPrivacy = (PrivacyMode)Enum.Parse(
                    typeof(PrivacyMode), change.Privacy);
                if (PrivacyLooseness(targetPrivacy) >
                    PrivacyLooseness(settings.Privacy))
                {
                    settings.PendingPrivacy = targetPrivacy.ToString();
                    settings.PendingPrivacyFrom = settings.Privacy.ToString();
                }
                else
                {
                    settings.Privacy = targetPrivacy;
                    settings.PendingPrivacy = null;
                    settings.PendingPrivacyFrom = null;
                }
            }
            if (change.TeachingMode.HasValue)
                settings.ExecutionTeachingMode = change.TeachingMode.Value;
            if (change.VisionOverride != null)
                settings.VisionOverride = (VisionOverride)Enum.Parse(
                    typeof(VisionOverride), change.VisionOverride);
            if (change.BusinessLocale != null)
                settings.BusinessLocale = change.BusinessLocale;
            if (change.HasSkill && setSkill != null) setSkill(change.SkillId);
            settings.ClampLimits();
        }

        /// <summary>Cloud-send looseness: LocalOnly (never send) &lt;
        /// AskBeforeSending &lt; CloudAllowed. Enum numeric order is
        /// NOT this order, never compare PrivacyMode numerically.</summary>
        public static int PrivacyLooseness(PrivacyMode mode)
        {
            if (mode == PrivacyMode.CloudAllowed) return 2;
            if (mode == PrivacyMode.AskBeforeSending) return 1;
            return 0; // LocalOnly
        }

        /// <summary>Apply confirmed pending provider/model and deferred
        /// mode/privacy loosening at request start. A pending loosening
        /// whose From state no longer matches (user changed mode/privacy
        /// meanwhile) is dropped, never overriding the newer choice.
        /// Returns true when settings changed (caller saves).</summary>
        public static bool ApplyPending(OmnixSettings settings)
        {
            if (settings == null ||
                (string.IsNullOrWhiteSpace(settings.PendingProviderId) &&
                 string.IsNullOrWhiteSpace(settings.PendingModel) &&
                 string.IsNullOrWhiteSpace(settings.PendingAgentMode) &&
                 string.IsNullOrWhiteSpace(settings.PendingPrivacy)))
                return false;
            if (!string.IsNullOrWhiteSpace(settings.PendingAgentMode))
            {
                if (string.Equals(settings.PendingAgentModeFrom,
                        settings.AgentMode.ToString(),
                        StringComparison.OrdinalIgnoreCase))
                    settings.AgentMode = AgentModePolicy.Parse(
                        settings.PendingAgentMode);
                settings.PendingAgentMode = null;
                settings.PendingAgentModeFrom = null;
            }
            if (!string.IsNullOrWhiteSpace(settings.PendingPrivacy))
            {
                // Exact names only: Enum.TryParse accepts "1", which
                // would turn a hand-edited numeric pending value into
                // CloudAllowed loosening.
                string pendingName = Canonical(settings.PendingPrivacy.Trim(),
                    "LocalOnly", "CloudAllowed", "AskBeforeSending");
                if (pendingName != null &&
                    string.Equals(settings.PendingPrivacyFrom,
                        settings.Privacy.ToString(),
                        StringComparison.OrdinalIgnoreCase))
                    settings.Privacy = (PrivacyMode)Enum.Parse(
                        typeof(PrivacyMode), pendingName);
                settings.PendingPrivacy = null;
                settings.PendingPrivacyFrom = null;
            }
            // A newer manual provider/model selection (chat menu,
            // another host) wins over the pending switch confirmed
            // from the old selection: drop it instead of silently
            // switching back. Legacy pending without From applies.
            bool pendingStale = false;
            if (!string.IsNullOrWhiteSpace(settings.PendingProviderFrom) &&
                !string.Equals(settings.PendingProviderFrom,
                    settings.SelectedProviderId,
                    StringComparison.OrdinalIgnoreCase))
                pendingStale = true;
            if (!pendingStale &&
                !string.IsNullOrWhiteSpace(settings.PendingModelFrom) &&
                settings.SelectedProviderId != null)
            {
                string currentModel = null;
                if (settings.Models != null)
                    settings.Models.TryGetValue(
                        settings.SelectedProviderId, out currentModel);
                if (!string.Equals(settings.PendingModelFrom,
                        currentModel, StringComparison.Ordinal))
                    pendingStale = true;
            }
            if (pendingStale)
            {
                settings.PendingProviderId = null;
                settings.PendingModel = null;
            }
            string provider = ProviderIds.FirstOrDefault(id => string.Equals(
                id, settings.PendingProviderId, StringComparison.OrdinalIgnoreCase));
            if (provider == null &&
                !string.IsNullOrWhiteSpace(settings.PendingProviderId))
            {
                // Pending provider no longer exists (removed/renamed/
                // hand-edited): drop the whole switch. Applying its
                // model to the currently selected provider silently
                // replaced that provider's chosen model.
                settings.PendingProviderId = null;
                settings.PendingModel = null;
                return true;
            }
            if (!string.IsNullOrWhiteSpace(settings.PendingModel) &&
                !ValidModel(settings.PendingModel))
            {
                // Corrupt/key-like pending model: drop the whole
                // switch. Switching provider alone would silently
                // replace the selected model with that provider's
                // saved one, which nobody confirmed.
                settings.PendingProviderId = null;
                settings.PendingModel = null;
                return true;
            }
            if (provider != null) settings.SelectedProviderId = provider;
            // A pending model belongs to its pending provider: when
            // that provider id is invalid/removed, the model must be
            // dropped with it, not written onto whatever provider is
            // currently selected (selected model stays). A model-only
            // pending (no provider id) still targets the selection.
            bool pendingProviderInvalid =
                !string.IsNullOrWhiteSpace(settings.PendingProviderId) &&
                provider == null;
            if (!pendingProviderInvalid && ValidModel(settings.PendingModel) &&
                !string.IsNullOrWhiteSpace(settings.SelectedProviderId))
            {
                if (settings.Models == null)
                    settings.Models = new Dictionary<string, string>();
                settings.Models[settings.SelectedProviderId] = settings.PendingModel.Trim();
                if (settings.SavedModels == null)
                    settings.SavedModels = new Dictionary<string, List<string>>();
                List<string> saved;
                if (!settings.SavedModels.TryGetValue(
                        settings.SelectedProviderId, out saved) || saved == null)
                    settings.SavedModels[settings.SelectedProviderId] =
                        saved = new List<string>();
                if (!saved.Contains(settings.PendingModel.Trim()))
                    saved.Insert(0, settings.PendingModel.Trim());
            }
            settings.PendingProviderId = null;
            settings.PendingModel = null;
            settings.PendingProviderFrom = null;
            settings.PendingModelFrom = null;
            return true;
        }
    }
}
