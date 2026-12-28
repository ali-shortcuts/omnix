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
        /// <summary>Kept-model cap per provider, enforced on load and
        /// save. The Settings keep-checkbox checks the same constant
        /// so the 501st keep is refused with a message instead of
        /// being silently dropped by the next save.</summary>
        public const int MaxSavedModelsPerProvider = 500;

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
        /// <summary>Selection the pending switch was confirmed from;
        /// a newer manual provider/model choice drops the pending
        /// switch instead of being overridden by it.</summary>
        public string PendingProviderFrom { get; set; }
        public string PendingModelFrom { get; set; }
        /// <summary>Confirmed model-requested LOOSENING of mode/privacy
        /// (Plan-&gt;Full, LocalOnly/AskBefore-&gt;CloudAllowed), deferred
        /// to next request start like provider/model: applied mid-request
        /// it silently turned later Plan-confirmed writes into Full
        /// auto-apply and later rounds into unasked cloud sends. The
        /// *From value is the state the loosening was confirmed from;
        /// if the user changed mode/privacy meanwhile, the pending
        /// loosening is dropped instead of overriding that choice.
        /// Tightening always applies immediately and clears pending.</summary>
        public string PendingAgentMode { get; set; }
        public string PendingAgentModeFrom { get; set; }
        public string PendingPrivacy { get; set; }
        public string PendingPrivacyFrom { get; set; }
        public string PreferredLocalProviderId { get; set; }
        /// <summary>Selected model per provider id. Product decision
        /// (documented, not silently changed): Custom/AgentRouter are
        /// single slots, so the pinned model carries across endpoint
        /// host changes; catalog/Working evidence does NOT carry
        /// (Settings fingerprint), and health cooldowns are per-host.</summary>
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
        /// <summary>Local feature-flag kill switches (pro-quality lane C):
        /// key -> enabled. Missing = default ON. Explicit false disables
        /// the feature immediately, overriding any remote manifest.</summary>
        public Dictionary<string, bool> FeatureFlagOverrides { get; set; }
        /// <summary>"stable" (default) or "canary" update channel.</summary>
        public string UpdateChannelName { get; set; }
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
        private static CustomProviderConfig CloneConfig(CustomProviderConfig config)
        {
            return new CustomProviderConfig
            {
                ApiType = config.ApiType,
                Name = config.Name,
                BaseUrl = config.BaseUrl,
                Model = config.Model,
                SupportsVision = config.SupportsVision
            };
        }

        /// <summary>Explicit write-back for an edited endpoint config
        /// (EndpointConfig returns a clone). Stored as a clone too, so
        /// later mutation of the caller's copy cannot leak in.</summary>
        /// <summary>The endpoint config OWNED by this provider id, or
        /// null for preset providers. EndpointConfig falls back to
        /// the Custom config for any id (display convenience), so
        /// mutating its result for a preset — e.g. clearing vision
        /// evidence on a Groq key rotation — silently wiped the
        /// Custom endpoint's evidence. Mutations must use this.</summary>
        public CustomProviderConfig TryEndpointConfig(string id)
        {
            // Live owned config (mutation path, e.g. clearing
            // vision evidence on key rotation then SaveExplicit):
            // EndpointConfig's clone would silently drop it.
            if (string.Equals(id, "agentrouter", StringComparison.OrdinalIgnoreCase))
            {
                if (AgentRouter == null)
                    AgentRouter = new CustomProviderConfig { Name = "Agent Router", BaseUrl = "https://agentrouter.org/v1", ApiType = "Anthropic", Model = "" };
                return AgentRouter;
            }
            if (string.Equals(id, "custom", StringComparison.OrdinalIgnoreCase))
            {
                if (CustomProvider == null)
                    CustomProvider = new CustomProviderConfig { Name = "My Endpoint", BaseUrl = "http://localhost:8080/v1", Model = "" };
                return CustomProvider;
            }
            return null;
        }

        public void SetEndpointConfig(string id, CustomProviderConfig config)
        {
            if (config == null) return;
            if (string.Equals(id, "agentrouter", StringComparison.OrdinalIgnoreCase))
                AgentRouter = CloneConfig(config);
            else if (string.Equals(id, "custom", StringComparison.OrdinalIgnoreCase))
                CustomProvider = CloneConfig(config);
        }

        public CustomProviderConfig EndpointConfig(string id)
        {
            // Return a clone: callers (gateway credential pinning, UI
            // editors) must not mutate live settings through the
            // returned reference, bypassing save/merge/rollback and
            // changing the destination of a later send unrecorded.
            // A read must never mutate settings: materializing the
            // default here meant any lookup (merge diff, privacy
            // identity, UI display) silently created an endpoint a
            // later save persisted although nobody entered it.
            // Defaults are returned as clones only; SetEndpointConfig
            // is the sole write path.
            if (string.Equals(id, "agentrouter", StringComparison.OrdinalIgnoreCase))
                return CloneConfig(AgentRouter ??
                    new CustomProviderConfig { Name = "Agent Router", BaseUrl = "https://agentrouter.org/v1", ApiType = "Anthropic", Model = "" });
            if (string.Equals(id, "custom", StringComparison.OrdinalIgnoreCase))
                return CloneConfig(CustomProvider ??
                    new CustomProviderConfig { Name = "My Endpoint", BaseUrl = "http://localhost:8080/v1", Model = "" });
            // Unknown/non-endpoint id: no endpoint. Returning the
            // Custom config here paired other providers' keys/UI
            // with the custom destination.
            return null;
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

        /// <summary>One-time legacy speed-preset migration for
        /// pre-schema-6 files: Slow 1500→700, Normal 800→250,
        /// Fast 300→100, Instant 1→0. Called by SettingsManager
        /// migration before the schema bump; never on save.</summary>
        public bool MigrateLegacySpeedPreset()
        {
            int legacySpeed = _executionStepDelayMs == 1500 ? 700
                : _executionStepDelayMs == 800 ? 250
                : _executionStepDelayMs == 300 ? 100
                : _executionStepDelayMs == 1 ? 0
                : _executionStepDelayMs;
            if (legacySpeed == _executionStepDelayMs) return false;
            _executionStepDelayMs = legacySpeed;
            return true;
        }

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
            // Legacy preset remap only for pre-schema-6 files: at the
            // current schema 300/800/1500 are legitimate slider choices
            // and must persist, not be rewritten on every clamp.
            int legacySpeed = SchemaVersion >= 6 ? _executionStepDelayMs
                : _executionStepDelayMs == 1500 ? 700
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
            // Case/whitespace variants ("left", " FLOATING ")
            // from a hand-edited or synced file are the same
            // user choice; resetting them to Right silently
            // undid the arrangement on every load. Only a
            // genuinely unknown dock falls back to Right.
            string dock = (TaskPaneDock ?? "").Trim();
            string normalizedDock =
                string.Equals(dock, "Left",
                    StringComparison.OrdinalIgnoreCase) ? "Left"
                : string.Equals(dock, "Floating",
                    StringComparison.OrdinalIgnoreCase) ? "Floating"
                : "Right";
            if (TaskPaneDock != normalizedDock)
            { TaskPaneDock = normalizedDock; changed = true; }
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
            // Models cap applies in NormalizeModels AFTER
            // case-variant dedupe, not before.
            // Endpoint URLs are stored plaintext (only keys are DPAPI):
            // an embedded secret (https://user:pass@host/v1?key=...) must
            // never persist. Strip userinfo/query/fragment on every
            // normalize (load and save); the adapter still refuses such
            // endpoints at send time, this keeps them off disk entirely.
            changed |= SanitizeEndpointUrl(CustomProvider);
            changed |= SanitizeEndpointUrl(AgentRouter);
            // Same for SavedModels: NormalizeSavedModels dedupes
            // before its 500 cap; pre-trimming lost unique models
            // sitting behind duplicates.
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
            changed |= TrimCapAssign(SelectedProviderId, 128, delegate(string v) { SelectedProviderId = v; });
            changed |= TrimCapAssign(PendingProviderId, 128, delegate(string v) { PendingProviderId = v; });
            changed |= TrimCapAssign(PendingModel, 512, delegate(string v) { PendingModel = v; });
            changed |= TrimCapAssign(PendingModelFrom, 512, delegate(string v) { PendingModelFrom = v; });
            // Secret-shaped pending model/from is a wrong-field
            // key paste: never persist it in clear.
            if (PendingModel != null && DropSecretModel(PendingModel).Length == 0 && PendingModel.Length > 0)
            { PendingModel = ""; changed = true; }
            if (PendingModelFrom != null && DropSecretModel(PendingModelFrom).Length == 0 && PendingModelFrom.Length > 0)
            { PendingModelFrom = ""; changed = true; }
            changed |= TrimCapAssign(PreferredLocalProviderId, 128, delegate(string v) { PreferredLocalProviderId = v; });
            changed |= CapAssign(BusinessLocale, 512, delegate(string v) { BusinessLocale = v; });
            changed |= TrimCapAssign(CloudflareAccountId, 256, delegate(string v) { CloudflareAccountId = v; });
            changed |= CapEndpoint(CustomProvider);
            changed |= CapEndpoint(AgentRouter);
            changed |= NormalizeModels();
            changed |= NormalizeSavedModels();
            // Feature-flag kill switches: only the three known keys
            // survive (a hand-edited file must not smuggle unbounded
            // entries); channel is stable|canary, anything else
            // normalizes to stable (null = default stable).
            if (FeatureFlagOverrides != null)
            {
                var known = new Dictionary<string, bool>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var kv in FeatureFlagOverrides)
                    foreach (var flag in FeatureFlagRegistry.All)
                    {
                        string key = FeatureFlagRegistry.Key(flag);
                        if (string.Equals(kv.Key, key,
                                StringComparison.OrdinalIgnoreCase))
                            known[key] = kv.Value;
                    }
                if (known.Count != FeatureFlagOverrides.Count)
                    changed = true;
                FeatureFlagOverrides = known;
            }
            if (UpdateChannelName != null &&
                !string.Equals(UpdateChannelName, "stable",
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(UpdateChannelName, "canary",
                    StringComparison.OrdinalIgnoreCase))
            { UpdateChannelName = "stable"; changed = true; }
            else if (UpdateChannelName != null &&
                UpdateChannelName != UpdateChannelName.ToLowerInvariant())
            {
                UpdateChannelName =
                    UpdateChannelName.ToLowerInvariant();
                changed = true;
            }
            return changed;
        }

        // Bidi-override/isolate and control characters in
        // prompt-riding or displayed settings (business locale,
        // endpoint name/model, provider ids) spoof text and ride
        // the prompt; only the model self-access path rejected
        // them. ZWNJ/ZWJ are real Persian orthography and stay.
        private static string StripBidiControls(string value)
        {
            if (value == null) return null;
            var sb = new System.Text.StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (c < ' ' || c == '\u007F' ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    c == '\u2060' || c == '\uFEFF' ||
                    c == '\u061C' || c == '\u200E' || c == '\u200F')
                    continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string CapString(string value, int max)
        {
            if (value == null || value.Length <= max) return value;
            int cut = max;
            if (cut > 0 && char.IsHighSurrogate(value[cut - 1])) cut--;
            return value.Substring(0, cut);
        }

        // Provider/account/model ids are looked up verbatim (registry,
        // Models map, privacy identity): surrounding whitespace from a
        // hand-edited or synced file must not orphan the selection.
        private static bool TrimCapAssign(string value, int max,
            Action<string> assign)
        {
            string trimmed = value == null ? null
                : StripBidiControls(value).Trim();
            string capped = CapString(trimmed, max);
            if (capped == value) return false;
            assign(capped);
            return true;
        }

        private static bool CapAssign(string value, int max,
            Action<string> assign)
        {
            string capped = CapString(StripBidiControls(value), max);
            if (capped == value) return false;
            assign(capped);
            return true;
        }

        // A known-secret-shaped value in a model field is a
        // wrong-field key paste: persisting it writes the key in
        // clear into settings.dat and sends it as "model" to the
        // selected provider (cross-provider leak). Drop it on
        // normalize; legitimate model ids never carry these prefixes.
        private static string DropSecretModel(string model)
        {
            return Security.LegacyKeyMigration.HasKnownSecretPrefix(model)
                ? "" : model;
        }

        private static bool CapTrimAssign(string value, int max,
            Action<string> assign)
        {
            if (value == null) return false;
            string capped = CapString(value.Trim(), max);
            if (capped == value) return false;
            assign(capped);
            return true;
        }

        private static bool CapEndpoint(CustomProviderConfig config)
        {
            if (config == null) return false;
            bool changed = false;
            string name = CapString(config.Name == null ? null : StripBidiControls(config.Name).Trim(), 128);
            if (name != config.Name) { config.Name = name; changed = true; }
            string url = CapString(config.BaseUrl == null ? null : config.BaseUrl.Trim(), 2048);
            if (url != config.BaseUrl) { config.BaseUrl = url; changed = true; }
            string model = CapString(config.Model == null ? null : StripBidiControls(config.Model).Trim(), 512);
            if (model != config.Model) { config.Model = model; changed = true; }
            string apiType = CapString(config.ApiType == null ? null : config.ApiType.Trim(), 32);
            if (apiType != config.ApiType) { config.ApiType = apiType; changed = true; }
            return changed;
        }

        // The 100-provider caps must never evict the selected (or
        // pending-switch) provider's model entry: dropping the
        // first keys lost the live selection to junk entries.
        private bool IsPreservedProviderKey(string key)
        {
            return string.Equals(key, SelectedProviderId,
                       StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(key, PendingProviderId,
                       StringComparison.OrdinalIgnoreCase);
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
                // Trim like SavedModels: " model-a " is the same model
                // everywhere, not a distinct broken selection.
                string value = DropSecretModel(
                    CapString((kv.Value ?? "").Trim(), 512));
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
                    if (excess.Count < normalized.Count - 100 &&
                        !IsPreservedProviderKey(key)) excess.Add(key);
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
                // Model ids are case-sensitive ("Model-A" and
                // "model-a" can be distinct catalog entries); only the
                // provider-id keys above compare case-insensitively.
                var seen = new HashSet<string>(StringComparer.Ordinal);
                if (kv.Value != null)
                    foreach (string entry in kv.Value)
                    {
                        if (string.IsNullOrWhiteSpace(entry)) { changed = true; continue; }
                        string capped = CapString(entry.Trim(), 512);
                        if (DropSecretModel(capped).Length == 0)
                        { changed = true; continue; }
                        if (capped != entry) changed = true;
                        if (!seen.Add(capped)) { changed = true; continue; }
                        entries.Add(capped);
                        if (entries.Count >= MaxSavedModelsPerProvider)
                        {
                            // Truncation is a change: without this
                            // the normalized (capped) map was never
                            // assigned when the kept prefix was clean.
                            if (kv.Value.Count > entries.Count)
                                changed = true;
                            break;
                        }
                    }
                List<string> existing;
                if (normalized.TryGetValue(key, out existing))
                {
                    changed = true;
                    foreach (string entry in entries)
                        if (!existing.Contains(entry) && existing.Count < MaxSavedModelsPerProvider)
                            existing.Add(entry);
                    continue;
                }
                normalized[key] = entries;
            }
            if (normalized.Count > 100)
            {
                var excess = new List<string>();
                foreach (var key in normalized.Keys)
                    if (excess.Count < normalized.Count - 100 &&
                        !IsPreservedProviderKey(key)) excess.Add(key);
                foreach (var key in excess) normalized.Remove(key);
                changed = true;
            }
            if (!object.Equals(SavedModels.Comparer, StringComparer.OrdinalIgnoreCase))
                changed = true;
            if (changed) SavedModels = normalized;
            return changed;
        }

        // Truncate a URL path before the first secret-bearing
        // segment: key=value, credential-name:value, a value
        // segment after a credential name (/token/<value>), or
        // a key-like segment (sk-...). Ordinary tenant/version
        // segments (/TenantA/v1) are untouched.
        private static string CutCredentialPathSegments(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            string[] segments = path.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i];
                for (int pass = 0; pass < 3; pass++)
                {
                    string decoded;
                    try { decoded = Uri.UnescapeDataString(seg); }
                    catch { break; }
                    if (decoded == seg) break;
                    seg = decoded;
                }
                bool cut = seg.IndexOf('=') > 0 ||
                    AiGateway.Http.ProviderProtocol
                        .IsKeyLikeSegment(seg);
                int colon = seg.IndexOf(':');
                if (!cut && colon > 0)
                    cut = AiGateway.Http.ProviderProtocol
                        .IsCredentialSegmentName(
                            seg.Substring(0, colon));
                if (!cut && i + 1 < segments.Length &&
                    segments[i + 1].Length > 0)
                    cut = AiGateway.Http.ProviderProtocol
                        .IsCredentialSegmentName(seg);
                if (cut)
                    return i == 0 ? "" :
                        string.Join("/", segments, 0, i);
            }
            return path;
        }

        private static bool SanitizeEndpointUrl(CustomProviderConfig config)
        {
            if (config == null || string.IsNullOrWhiteSpace(config.BaseUrl))
                return false;
            string raw = config.BaseUrl.Trim();
            string original = raw;
            // Percent-encoded query/fragment delimiters (%3fkey=...,
            // %23token=...) hide in the path: Uri.Query stays empty,
            // so the secret persisted verbatim in plaintext settings.
            // Cut at the encoded delimiter like a literal one.
            int encodedCut = -1;
            for (int i = 0; i + 2 < raw.Length; i++)
            {
                if (raw[i] != '%') continue;
                // Skip %-encoding layers (%253f is a double-encoded
                // '?', %252523 a triple-encoded '#'): one decode
                // anywhere revives the delimiter and the secret
                // after it persisted verbatim. A literal %25 not
                // followed by an encoded delimiter stays.
                // Pattern: '%' + ("25" per extra encoding layer)
                // + delimiter hex (%3f, %253f, %252523).
                int j = i + 1;
                while (j + 1 < raw.Length &&
                       string.Equals(raw.Substring(j, 2), "25",
                           StringComparison.Ordinal))
                    j += 2;
                if (j + 1 >= raw.Length) continue;
                string hex = raw.Substring(j, 2);
                if (string.Equals(hex, "3f", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(hex, "23", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(hex, "3b", StringComparison.OrdinalIgnoreCase))
                { encodedCut = i; break; }
            }
            // Cut, then KEEP sanitizing: returning here left
            // user:pass@ in plaintext settings whenever an encoded
            // delimiter was also present.
            if (encodedCut >= 0)
                raw = raw.Substring(0, encodedCut);
            Uri uri;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp &&
                 uri.Scheme != Uri.UriSchemeHttps))
            {
                // Adapter validation reports the bad URL, but a pasted
                // secret must never persist just because the URL is
                // malformed/non-http (ftp://user:pass@host?key=...,
                // //user:pass@host, host/v1?api_key=...): strip
                // query/fragment/userinfo textually, keep the rest as
                // typed for the validation message.
                string stripped = raw;
                int cut = stripped.IndexOfAny(new[] { '?', '#', ';' });
                if (cut >= 0) stripped = stripped.Substring(0, cut);
                int authority = stripped.IndexOf("://",
                    StringComparison.Ordinal);
                int authStart = authority >= 0 ? authority + 3
                    : stripped.StartsWith("//", StringComparison.Ordinal)
                        ? 2 : 0;
                int slash = stripped.IndexOf('/', authStart);
                int authEnd = slash >= 0 ? slash : stripped.Length;
                int at = -1;
                for (int i = authStart; i < authEnd; i++)
                    if (stripped[i] == '@') at = i;
                if (at >= authStart)
                    stripped = stripped.Substring(0, authStart) +
                               stripped.Substring(at + 1);
                int pathSlash = stripped.IndexOf('/', authStart);
                if (pathSlash >= 0)
                    stripped = stripped.Substring(0, pathSlash) +
                        CutCredentialPathSegments(
                            stripped.Substring(pathSlash));
                if (stripped == original) return false;
                config.BaseUrl = stripped;
                return true;
            }
            // A ;matrix-param (jsessionid=...) is a credential
            // carrier like the query: cut it from the path too.
            // So is a secret path segment (/v1/key=..., a value
            // after /token/, an sk-... segment): it persisted
            // verbatim in plaintext settings.
            int semi = uri.AbsolutePath.IndexOf(';');
            string path = semi >= 0
                ? uri.AbsolutePath.Substring(0, semi)
                : uri.AbsolutePath;
            string cleanPath = CutCredentialPathSegments(path);
            if (string.IsNullOrEmpty(uri.UserInfo) &&
                string.IsNullOrEmpty(uri.Query) &&
                string.IsNullOrEmpty(uri.Fragment) && semi < 0 &&
                cleanPath == uri.AbsolutePath)
            {
                if (raw == original) return false;
                config.BaseUrl = raw;
                return true;
            }
            var clean = new UriBuilder(uri)
            {
                UserName = "",
                Password = "",
                Query = "",
                Fragment = ""
            };
            clean.Path = cleanPath;
            config.BaseUrl = clean.Uri.ToString().TrimEnd('/');
            return true;
        }

        private static string StripEmbeddedUrlSecret(string raw)
        {
            string result = raw;
            if (result.StartsWith("//", StringComparison.Ordinal))
                result = "https:" + result;
            int schemeEnd = result.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd > 0)
            {
                int authorityStart = schemeEnd + 3;
                int pathStart = result.IndexOf('/', authorityStart);
                int authorityEnd = pathStart < 0 ? result.Length : pathStart;
                int at = result.LastIndexOf('@', authorityEnd - 1,
                    authorityEnd - authorityStart);
                if (at >= authorityStart)
                    result = result.Substring(0, authorityStart) +
                             result.Substring(at + 1);
            }
            int query = result.IndexOf('?');
            if (query >= 0) result = result.Substring(0, query);
            int frag = result.IndexOf('#');
            if (frag >= 0) result = result.Substring(0, frag);
            return result;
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
                ApiType = "OpenAI",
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
