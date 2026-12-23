using System;
using System.Collections.Generic;

namespace OMNIX.Core.Settings
{
    /// <summary>Layer 7.5 privacy modes. Default on first install: CloudAllowed; existing explicit choices are preserved.</summary>
    public enum PrivacyMode
    {
        LocalOnly = 0,
        CloudAllowed = 1,
        AskBeforeSending = 2
    }

    public enum ThemeMode
    {
        System = 0,
        Light = 1,
        Dark = 2
    }

    public sealed class CustomProviderConfig
    {
        public string ApiType { get; set; } // OpenAI (default for existing settings) or Anthropic
        public string Name { get; set; }
        public string BaseUrl { get; set; }
        public string Model { get; set; }
        /// <summary>Last explicit model-capability probe result when available (null = unknown). Connection tests never infer Vision support.</summary>
        public bool? SupportsVision { get; set; }
    }

    /// <summary>
    /// POCO settings. API keys are NEVER stored here in plain text — SettingsManager keeps them
    /// DPAPI-protected in a separate dictionary.
    /// </summary>
    public sealed class OmnixSettings
    {
        public int SchemaVersion { get; set; }

        public PrivacyMode Privacy { get; set; }
        // Dark initializer: a partial settings file omitting Theme
        // must get the black default, not System (light on light
        // Windows). An explicit System in the file still wins.
        public ThemeMode Theme { get; set; } = ThemeMode.Dark;
        public string UiLanguage { get; set; }
        public string SelectedProviderId { get; set; }
        /// <summary>Confirmed model-requested provider/model switch,
        /// applied only at next request start (never mid-write).</summary>
        public string PendingProviderId { get; set; }
        public string PendingModel { get; set; }
        public string PreferredLocalProviderId { get; set; }
        public Dictionary<string, string> Models { get; set; }
        public Dictionary<string, List<string>> SavedModels { get; set; }
        private int _executionStepDelayMs;
        public int ExecutionStepDelayMs
        {
            get { return _executionStepDelayMs; }
            set { _executionStepDelayMs = value; }
        }
        public bool ExecutionTeachingMode { get; set; }
        /// <summary>Temporary debugging (Ali, explicit): the local bug
        /// monitor records the FULL chat text — every user message and
        /// every model reply, start to end — so a failure can be
        /// reconstructed exactly. Default ON, including settings files
        /// written before this field existed (missing = on; only an
        /// explicit false opts out). Secrets/API keys are redacted
        /// before writing and are never recorded. Disclosed in
        /// Settings next to the opt-out checkbox and inside the bug
        /// report itself; turn it off there any time.</summary>
        public bool? MonitorFullChatText { get; set; } = true;
        public bool MonitorFullChatTextEnabled
        {
            get { return MonitorFullChatText != false; }
        }
        /// <summary>Vision override for the final-result screenshot check:
        /// Auto (known-model table + provider flags), Yes (model sees images),
        /// No (never send an image; structural layout check instead).
        /// Default Auto; old settings files deserialize as Auto.</summary>
        public Tools.VisionOverride VisionOverride { get; set; }
        public string BusinessLocale { get; set; }
        /// <summary>Per-app standing instructions (competitor P9): keys
        /// excel/word/powerpoint, each a short user-written block injected
        /// into every request in that app only. Null in settings files
        /// written before the feature existed; ClampLimits sanitizes.</summary>
        public Dictionary<string, string> StandingInstructions { get; set; }
        public string CloudflareAccountId { get; set; }
        /// <summary>LEGACY, read-only for migration: the old "confirm every
        /// edit" checkbox was removed (Ask/Plan/Edit supersede it). The
        /// property stays so settings files written by older builds still
        /// deserialize; SettingsManager consumes and clears it once via
        /// <see cref="ConsumeLegacyConfirmEveryWrite"/>. Nothing else may
        /// read it to decide behaviour.</summary>
        public bool ConfirmEveryWrite { get; set; }
        /// <summary>Ask/Plan/Edit permission mode. Plan (0) is the default,
        /// including for settings files written before the mode existed.</summary>
        public Tools.AgentMode AgentMode { get; set; }

        /// <summary>One-time migration of the legacy ConfirmEveryWrite
        /// flag. Returns true when the settings changed (caller saves).
        /// Safety rules: legacy true meant "confirm writes", which is
        /// exactly Plan (already the default), so it never loosens or
        /// tightens an explicit Ask/Edit choice; legacy false was also
        /// the old default, so it must NOT be read as consent to Edit
        /// auto-apply. Either way the flag is cleared so it cannot
        /// re-fire on later loads.</summary>
        public static bool ConsumeLegacyConfirmEveryWrite(OmnixSettings settings)
        {
            if (settings == null || !settings.ConfirmEveryWrite) return false;
            settings.ConfirmEveryWrite = false;
            return true;
        }
        public CustomProviderConfig CustomProvider { get; set; }
        public CustomProviderConfig AgentRouter { get; set; }
        public CustomProviderConfig EndpointConfig(string id)
        {
            if (string.Equals(id, "agentrouter", StringComparison.OrdinalIgnoreCase))
            {
                if (AgentRouter == null) AgentRouter = new CustomProviderConfig { Name = "Agent Router", BaseUrl = "https://agentrouter.org/v1", ApiType = "Anthropic", Model = "" };
                return AgentRouter;
            }
            // A settings file with "CustomProvider": null must not turn
            // every endpoint lookup into a NullReferenceException.
            if (CustomProvider == null)
                CustomProvider = new CustomProviderConfig { Name = "My Endpoint", BaseUrl = "http://localhost:8080/v1", Model = "" };
            return CustomProvider;
        }
        private int _historyMaxMessages;
        private int _historyMaxAgeDays;
        private int _contextMaxCells;
        private int _contextMaxChars;
        private int _contextMaxTokens;
        public int HistoryMaxMessages
        {
            get { return _historyMaxMessages; }
            set { _historyMaxMessages = value; }
        }
        public int HistoryMaxAgeDays
        {
            get { return _historyMaxAgeDays; }
            set { _historyMaxAgeDays = value; }
        }
        public int ContextMaxCells
        {
            get { return _contextMaxCells; }
            set { _contextMaxCells = value; }
        }
        public int ContextMaxChars
        {
            get { return _contextMaxChars; }
            set { _contextMaxChars = value; }
        }
        public int ContextMaxTokens
        {
            get { return _contextMaxTokens; }
            set { _contextMaxTokens = value; }
        }
        public bool PreferLocalWhenAvailable { get; set; }
        /// <summary>User-resized task pane width in device-independent
        /// pixels (Ui.TaskPaneWidth), shared by Excel/Word/PowerPoint.
        /// 0 = never resized: the responsive default applies. Settings
        /// files written before this field existed deserialize as 0, so
        /// existing users get the new wider default on first open and
        /// their own width from then on. ClampLimits sanitizes.</summary>
        public int TaskPaneWidthDip { get; set; }
        /// <summary>User-arranged task pane dock: "Right" (default),
        /// "Left" or "Floating" (only when explicitly chosen in the
        /// pane menu). Re-asserted on every show so first open starts
        /// docked at the standard place/size instead of floating in
        /// the middle of the host window. ClampLimits sanitizes.</summary>
        public string TaskPaneDock { get; set; } = "Right";

        /// <summary>
        /// Floors AND ceilings for every numeric limit. Only floors existed,
        /// and they ran only during old-schema migration: a current-schema
        /// settings file with HistoryMaxAgeDays=int.MaxValue made
        /// DateTime.AddDays throw on every history load (history silently
        /// empty), and ContextMaxChars=int.MaxValue disabled context caps.
        /// Returns true when anything changed. Safe on null collections.
        /// </summary>
        public bool ClampLimits()
        {
            bool changed = false;
            changed |= Clamp(ref _historyMaxMessages, 500, 10, 10000);
            changed |= Clamp(ref _historyMaxAgeDays, 30, 1, 3650);
            changed |= Clamp(ref _contextMaxCells, 2000, 10, 50000);
            changed |= Clamp(ref _contextMaxChars, 6000, 500, 128 * 1024);
            changed |= Clamp(ref _contextMaxTokens, 3000, 100, 128 * 1024);
            // Legacy speed presets migrate to the faster clear presets:
            // Slow 1500→700, Normal 800→250, Fast 300→100, Instant 1→0.
            int legacySpeed = _executionStepDelayMs == 1500 ? 700
                : _executionStepDelayMs == 800 ? 250
                : _executionStepDelayMs == 300 ? 100
                : _executionStepDelayMs == 1 ? 0
                : _executionStepDelayMs;
            if (legacySpeed != _executionStepDelayMs)
            { _executionStepDelayMs = legacySpeed; changed = true; }
            changed |= Clamp(ref _executionStepDelayMs, 250, 0, 5000);
            // Pane width: 0 (never resized) is a real value and must
            // survive; only out-of-range hand-edited values are clamped.
            int paneWidthDip = Ui.TaskPaneWidth.SanitizeSavedDip(TaskPaneWidthDip);
            if (paneWidthDip != TaskPaneWidthDip)
            { TaskPaneWidthDip = paneWidthDip; changed = true; }
            if (TaskPaneDock != "Right" && TaskPaneDock != "Left" &&
                TaskPaneDock != "Floating")
            { TaskPaneDock = "Right"; changed = true; }
            // Out-of-range enum values from a hand-edited/corrupt file
            // fail SAFE, never open: an unknown AgentMode was neither
            // Ask (blocked) nor Plan (confirm), so writes auto-applied
            // like Edit; an unknown Privacy must not read as cloud-ok.
            if (!Enum.IsDefined(typeof(PrivacyMode), Privacy))
            { Privacy = PrivacyMode.AskBeforeSending; changed = true; }
            if (!Enum.IsDefined(typeof(ThemeMode), Theme))
            { Theme = ThemeMode.Dark; changed = true; }
            if (!Enum.IsDefined(typeof(Tools.AgentMode), AgentMode))
            { AgentMode = Tools.AgentMode.Plan; changed = true; }
            if (!Enum.IsDefined(typeof(Tools.VisionOverride), VisionOverride))
            { VisionOverride = Tools.VisionOverride.Auto; changed = true; }
            // Standing instructions: only the three app keys, each capped
            // (Agent.StandingInstructions.MaxChars). A hand-edited file
            // must not smuggle an unbounded prompt block or a fourth app.
            if (StandingInstructions != null)
                changed |= Agent.StandingInstructions.Sanitize(StandingInstructions);
            if (Models != null && Models.Count > 100)
            {
                var excess = new List<string>();
                foreach (var key in Models.Keys)
                    if (excess.Count < Models.Count - 100) excess.Add(key);
                foreach (var key in excess) Models.Remove(key);
                changed = true;
            }
            // Endpoint URLs are stored plaintext (only keys are DPAPI):
            // an embedded secret (https://user:pass@host/v1?key=...) must
            // never persist. Strip userinfo/query/fragment on every
            // normalize (load and save); the adapter still refuses such
            // endpoints at send time, this keeps them off disk entirely.
            changed |= SanitizeEndpointUrl(CustomProvider);
            changed |= SanitizeEndpointUrl(AgentRouter);
            if (SavedModels != null)
            {
                foreach (var kv in SavedModels)
                {
                    if (kv.Value != null && kv.Value.Count > 500)
                    {
                        kv.Value.RemoveRange(500, kv.Value.Count - 500);
                        changed = true;
                    }
                }
            }
            // String lengths were uncapped: one huge paste (custom model,
            // endpoint, locale) or a hand-edited file could push
            // settings.dat past the loader's 4 MB gate, after which the
            // next start reads it as corrupt and every stored API key is
            // unreachable. Cap every persisted string here (load + save
            // both pass through migration) and normalize the model maps:
            // JSON deserialization gives case-sensitive dictionaries, so
            // {"Gemini":..,"gemini":..} survived as two entries and the
            // winner depended on serialization order.
            changed |= CapAssign(UiLanguage, 32, delegate(string v) { UiLanguage = v; });
            changed |= CapAssign(SelectedProviderId, 128, delegate(string v) { SelectedProviderId = v; });
            changed |= CapAssign(PendingProviderId, 128, delegate(string v) { PendingProviderId = v; });
            changed |= CapAssign(PendingModel, 512, delegate(string v) { PendingModel = v; });
            changed |= CapAssign(PreferredLocalProviderId, 128, delegate(string v) { PreferredLocalProviderId = v; });
            changed |= CapAssign(BusinessLocale, 512, delegate(string v) { BusinessLocale = v; });
            changed |= CapAssign(CloudflareAccountId, 256, delegate(string v) { CloudflareAccountId = v; });
            changed |= CapEndpoint(CustomProvider);
            changed |= CapEndpoint(AgentRouter);
            changed |= NormalizeModels();
            changed |= NormalizeSavedModels();
            return changed;
        }

        private static string CapString(string value, int max)
        {
            if (value == null || value.Length <= max) return value;
            int cut = max;
            if (cut > 0 && char.IsHighSurrogate(value[cut - 1])) cut--;
            return value.Substring(0, cut);
        }

        private static bool CapAssign(string value, int max,
            Action<string> assign)
        {
            string capped = CapString(value, max);
            if (capped == value) return false;
            assign(capped);
            return true;
        }

        private static bool CapEndpoint(CustomProviderConfig config)
        {
            if (config == null) return false;
            bool changed = false;
            string name = CapString(config.Name, 128);
            if (name != config.Name) { config.Name = name; changed = true; }
            string url = CapString(config.BaseUrl, 2048);
            if (url != config.BaseUrl) { config.BaseUrl = url; changed = true; }
            string model = CapString(config.Model, 512);
            if (model != config.Model) { config.Model = model; changed = true; }
            string apiType = CapString(config.ApiType, 32);
            if (apiType != config.ApiType) { config.ApiType = apiType; changed = true; }
            return changed;
        }

        private bool NormalizeModels()
        {
            if (Models == null) return false;
            var normalized = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            foreach (var kv in Models)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Key.Length > 128)
                { changed = true; continue; }
                string key = kv.Key.Trim();
                if (key != kv.Key) changed = true;
                string value = CapString(kv.Value ?? "", 512);
                if (value != (kv.Value ?? "")) changed = true;
                string existing;
                if (normalized.TryGetValue(key, out existing))
                {
                    changed = true;
                    // Keep the non-empty choice when case variants collide.
                    if (string.IsNullOrWhiteSpace(existing) &&
                        !string.IsNullOrWhiteSpace(value))
                        normalized[key] = value;
                    continue;
                }
                normalized[key] = value;
            }
            if (normalized.Count > 100)
            {
                var excess = new List<string>();
                foreach (var key in normalized.Keys)
                    if (excess.Count < normalized.Count - 100) excess.Add(key);
                foreach (var key in excess) normalized.Remove(key);
                changed = true;
            }
            if (!object.Equals(Models.Comparer, StringComparer.OrdinalIgnoreCase))
                changed = true;
            if (changed) Models = normalized;
            return changed;
        }

        private bool NormalizeSavedModels()
        {
            if (SavedModels == null) return false;
            var normalized = new Dictionary<string, List<string>>(
                StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            foreach (var kv in SavedModels)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Key.Length > 128)
                { changed = true; continue; }
                string key = kv.Key.Trim();
                if (key != kv.Key) changed = true;
                var entries = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (kv.Value != null)
                    foreach (string entry in kv.Value)
                    {
                        if (string.IsNullOrWhiteSpace(entry)) { changed = true; continue; }
                        string capped = CapString(entry.Trim(), 512);
                        if (capped != entry) changed = true;
                        if (!seen.Add(capped)) { changed = true; continue; }
                        entries.Add(capped);
                        if (entries.Count >= 500) break;
                    }
                List<string> existing;
                if (normalized.TryGetValue(key, out existing))
                {
                    changed = true;
                    foreach (string entry in entries)
                        if (!existing.Contains(entry) && existing.Count < 500)
                            existing.Add(entry);
                    continue;
                }
                normalized[key] = entries;
            }
            if (normalized.Count > 100)
            {
                var excess = new List<string>();
                foreach (var key in normalized.Keys)
                    if (excess.Count < normalized.Count - 100) excess.Add(key);
                foreach (var key in excess) normalized.Remove(key);
                changed = true;
            }
            if (!object.Equals(SavedModels.Comparer, StringComparer.OrdinalIgnoreCase))
                changed = true;
            if (changed) SavedModels = normalized;
            return changed;
        }

        private static bool SanitizeEndpointUrl(CustomProviderConfig config)
        {
            if (config == null || string.IsNullOrWhiteSpace(config.BaseUrl))
                return false;
            string raw = config.BaseUrl.Trim();
            Uri uri;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp &&
                 uri.Scheme != Uri.UriSchemeHttps))
                return false; // adapter validation reports it; keep as typed
            if (string.IsNullOrEmpty(uri.UserInfo) &&
                string.IsNullOrEmpty(uri.Query) &&
                string.IsNullOrEmpty(uri.Fragment))
                return false;
            var clean = new UriBuilder(uri)
            {
                UserName = "",
                Password = "",
                Query = "",
                Fragment = ""
            };
            config.BaseUrl = clean.Uri.ToString().TrimEnd('/');
            return true;
        }

        private static bool Clamp(ref int value, int fallback, int min, int max)
        {
            int clamped = value <= 0 && min > 0 ? fallback
                : value < min ? min
                : value > max ? max : value;
            if (clamped == value) return false;
            value = clamped;
            return true;
        }

        public static OmnixSettings CreateDefaults()
        {
            var s = new OmnixSettings();
            s.SchemaVersion = 6;
            s.Privacy = PrivacyMode.CloudAllowed;
            s.SavedModels = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            s.ExecutionStepDelayMs = 250;
            s.BusinessLocale = "Afghanistan; Dari; currency AFN";
            s.StandingInstructions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            s.Theme = ThemeMode.Dark; // default black chat background (Ali)
            s.UiLanguage = "en";
            s.SelectedProviderId = "kilo"; // keyless free-first: works on first run without an API key
            s.PreferredLocalProviderId = "ollama";
            // No preselected/default model for any provider (incl.
            // NVIDIA Nemotron): Settings shows only "Custom model"
            // until the user selects a detected model or types one.
            s.Models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "gemini", "" },
                { "groq", "" },
                { "openrouter", "" },
                { "mistral", "" },
                { "huggingface", "" },
                { "cerebras", "" },
                { "kilo", "" },
                { "zai", "" },
                { "cohere", "" },
                { "qwen", "" },
                { "sambanova", "" },
                { "nvidia", "" },
                { "siliconflow", "" },
                { "cloudflare", "" },
                { "ollama", "" },
                { "lmstudio", "" },
                { "custom", "" }
            };
            s.CustomProvider = new CustomProviderConfig
            {
                Name = "My Endpoint",
                BaseUrl = "http://localhost:8080/v1",
                Model = ""
            };
            s.HistoryMaxMessages = 500;
            s.HistoryMaxAgeDays = 30;
            s.ContextMaxCells = 2000;
            s.ContextMaxChars = 6000;
            s.ContextMaxTokens = 3000;
            s.PreferLocalWhenAvailable = false;
            return s;
        }
    }
}
