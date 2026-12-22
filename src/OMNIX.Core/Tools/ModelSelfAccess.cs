using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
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
                ["providerId"] = settings.SelectedProviderId ?? "",
                ["model"] = CurrentModel(settings),
                ["pendingProviderId"] = settings.PendingProviderId ?? "",
                ["pendingModel"] = settings.PendingModel ?? "",
                ["language"] = settings.UiLanguage ?? "en",
                ["agentMode"] = AgentModePolicy.DisplayName(settings.AgentMode, false),
                ["speed"] = SpeedName(settings.ExecutionStepDelayMs),
                ["executionStepDelayMs"] = settings.ExecutionStepDelayMs,
                ["theme"] = settings.Theme.ToString(),
                ["privacy"] = settings.Privacy.ToString(),
                ["teachingMode"] = settings.ExecutionTeachingMode,
                ["visionOverride"] = settings.VisionOverride.ToString(),
                ["businessLocale"] = settings.BusinessLocale ?? "",
                ["pinnedSkillId"] = pinnedSkillId ?? "auto",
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
                    ["model"] = model ?? "",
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
            try { root = JObject.Parse(argumentsJson ?? "{}"); }
            catch { error = "update_omnix_settings arguments must be one JSON object."; return null; }
            var changes = root["changes"] as JObject ?? root;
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
                string value = property.Value != null &&
                    property.Value.Type == JTokenType.String
                    ? ((string)property.Value).Trim() : null;
                switch (field)
                {
                    case "providerId":
                        change.ProviderId = ProviderIds.FirstOrDefault(id =>
                            string.Equals(id, value, StringComparison.OrdinalIgnoreCase));
                        if (change.ProviderId == null)
                        { error = "Unknown providerId. Call read_omnix_settings for exact ids."; return null; }
                        AddLine(change, "Provider (next request): " +
                            settings.SelectedProviderId + " → " + change.ProviderId,
                            "ارائه‌دهنده (درخواست بعدی): " + settings.SelectedProviderId +
                            " ← " + change.ProviderId);
                        break;
                    case "model":
                        if (!ValidModel(value))
                        { error = "model must be 1-200 visible characters."; return null; }
                        change.Model = value;
                        AddLine(change, "Model (next request): " + CurrentModel(settings) +
                            " → " + value, "مدل (درخواست بعدی): " + value);
                        break;
                    case "language":
                        if (value != "fa" && value != "en")
                        { error = "language must be fa or en."; return null; }
                        change.Language = value;
                        AddLine(change, "Language: " + settings.UiLanguage + " → " + value,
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
                        AddLine(change, "Mode: " +
                            AgentModePolicy.DisplayName(settings.AgentMode, false) +
                            " → " + modeName,
                            "حالت: " + AgentModePolicy.DisplayName(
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
                        AddLine(change, "Privacy: " + settings.Privacy + " → " + change.Privacy,
                            "حریم خصوصی: " + change.Privacy);
                        break;
                    case "teachingMode":
                        if (property.Value.Type != JTokenType.Boolean)
                        { error = "teachingMode must be true or false."; return null; }
                        change.TeachingMode = (bool)property.Value;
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
                            value.Any(char.IsControl))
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

        private static bool ValidModel(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value.Length <= 200 &&
                   !value.Any(char.IsControl);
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
                settings.PendingProviderId = change.ProviderId ??
                    settings.SelectedProviderId;
                settings.PendingModel = change.Model;
            }
            if (change.Language != null) settings.UiLanguage = change.Language;
            if (change.AgentMode != null)
                settings.AgentMode = AgentModePolicy.Parse(change.AgentMode);
            if (change.Speed != null)
                settings.ExecutionStepDelayMs = SpeedDelay(change.Speed);
            if (change.Theme != null)
                settings.Theme = (ThemeMode)Enum.Parse(typeof(ThemeMode), change.Theme);
            if (change.Privacy != null)
                settings.Privacy = (PrivacyMode)Enum.Parse(typeof(PrivacyMode), change.Privacy);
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

        /// <summary>Apply a confirmed pending provider/model at request
        /// start. Returns true when settings changed (caller saves).</summary>
        public static bool ApplyPending(OmnixSettings settings)
        {
            if (settings == null ||
                (string.IsNullOrWhiteSpace(settings.PendingProviderId) &&
                 string.IsNullOrWhiteSpace(settings.PendingModel)))
                return false;
            string provider = ProviderIds.FirstOrDefault(id => string.Equals(
                id, settings.PendingProviderId, StringComparison.OrdinalIgnoreCase));
            if (provider != null) settings.SelectedProviderId = provider;
            if (ValidModel(settings.PendingModel) &&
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
            return true;
        }
    }
}
