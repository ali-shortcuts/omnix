using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Security;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Settings
{
    /// <summary>
    /// Layer 8 (Storage): settings + DPAPI-encrypted API keys at %LOCALAPPDATA%\OMNIX\settings.dat.
    /// API keys are never stored in plain text and never logged. Schema migrations preserve
    /// explicit user choices and only replace model ids that exactly match known obsolete OMNIX defaults.
    /// </summary>
    public sealed class SettingsManager
    {
        private static readonly object Gate = new object();
        private static SettingsManager _instance;
        public static SettingsManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (Gate)
                    {
                        if (_instance == null) _instance = new SettingsManager();
                    }
                }
                return _instance;
            }
        }

        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OMNIXS01");
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OMNIX::v1::DPAPI");

        private readonly string _path;
        private readonly Dictionary<string, string> _plainKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public OmnixSettings Settings { get; private set; }

        public SettingsManager()
        {
            _path = Path.Combine(Logger.BaseDir, "settings.dat");
            Load();
        }

        public string SettingsFilePath { get { return _path; } }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path))
                {
                    Settings = OmnixSettings.CreateDefaults();
                    Logger.Startup("settings.dat not found — defaults created (privacy=CloudAllowed)");
                    return;
                }

                // Size gate BEFORE reading: ReadAllBytes on a huge/corrupt
                // settings.dat would allocate it whole inside Office.
                if (new FileInfo(_path).Length > 4 * 1024 * 1024)
                {
                    BackupCorrupt("oversized");
                    Settings = CorruptDefaults();
                    return;
                }
                byte[] blob = File.ReadAllBytes(_path);
                if (blob.Length < Magic.Length + 4 || !StartsWith(blob, Magic))
                {
                    BackupCorrupt("bad magic");
                    Settings = CorruptDefaults();
                    return;
                }

                string json = Encoding.UTF8.GetString(blob, Magic.Length, blob.Length - Magic.Length);
                var dto = JsonConvert.DeserializeObject<SettingsDto>(json,
                    new JsonSerializerSettings { MaxDepth = 32 });
                if (dto == null || dto.Settings == null)
                {
                    BackupCorrupt("null payload");
                    Settings = CorruptDefaults();
                    return;
                }

                Settings = dto.Settings;
                bool migrated = MigrateSettingsIfNeeded();
                bool foundPlaintextKeys;
                JObject settingsRoot;
                using (var reader = new JsonTextReader(new StringReader(json)))
                {
                    reader.MaxDepth = 32;
                    settingsRoot = JObject.Load(reader);
                }
                var legacyKeys = LegacyKeyMigration.ExtractPlaintextKeys(
                    settingsRoot, out foundPlaintextKeys);

                lock (_plainKeys)
                {
                    _plainKeys.Clear();
                    if (dto.ProtectedKeys != null)
                    {
                        int keyBudget = 100;
                        foreach (var kv in dto.ProtectedKeys)
                        {
                            if (--keyBudget < 0 || kv.Key == null || kv.Key.Length > 64 ||
                                kv.Value == null || kv.Value.Length > 16384)
                                continue;
                            try
                            {
                                byte[] prot = Convert.FromBase64String(kv.Value);
                                byte[] plain = ProtectedData.Unprotect(prot, Entropy, DataProtectionScope.CurrentUser);
                                try
                                {
                                    _plainKeys[kv.Key] = Encoding.UTF8.GetString(plain);
                                }
                                finally
                                {
                                    Array.Clear(plain, 0, plain.Length);
                                    Array.Clear(prot, 0, prot.Length);
                                }
                            }
                            catch (Exception ex)
                            {
                                Logger.Error("settings", "Could not unprotect API key for provider '" + kv.Key + "' — key reset.", ex);
                            }
                        }
                    }
                }

                if (foundPlaintextKeys)
                {
                    // Lift legacy plaintext keys into the DPAPI store (protected
                    // values win) and re-save so no plaintext key remains on disk.
                    lock (_plainKeys)
                    {
                        foreach (var kv in legacyKeys)
                            if (!_plainKeys.ContainsKey(kv.Key)) _plainKeys[kv.Key] = kv.Value;
                    }
                    Save();
                    Logger.Startup("legacy plaintext API key fields migrated to DPAPI storage and purged from settings.dat");
                }
                else if (migrated)
                {
                    Save();
                    Logger.Startup("settings schema migrated to v" + Settings.SchemaVersion + " without replacing explicit user model choices");
                }

                Logger.Startup("settings loaded: provider=" + Settings.SelectedProviderId + " privacy=" + Settings.Privacy);
            }
            catch (Exception ex)
            {
                Logger.Error("settings", "Failed to load settings — fail-safe defaults used.", ex);
                Settings = CorruptDefaults();
            }
        }

        // Corruption must never fail open to cloud sending: a corrupt file
        // may have erased LocalOnly/AskBeforeSending, so default to asking.
        private static OmnixSettings CorruptDefaults()
        {
            var s = OmnixSettings.CreateDefaults();
            s.Privacy = PrivacyMode.AskBeforeSending;
            return s;
        }

        private bool MigrateSettingsIfNeeded()
        {
            bool changed = false;
            if (Settings == null) return false;

            if (Settings.Models == null)
            {
                Settings.Models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                changed = true;
            }

            // v1 -> v2: replace only the exact cloud defaults previously shipped by OMNIX.
            if (Settings.SchemaVersion < 2)
            {
                string model;
                if (!Settings.Models.TryGetValue("gemini", out model) || string.IsNullOrWhiteSpace(model) ||
                    string.Equals(model, "gemini-2.0-flash", StringComparison.OrdinalIgnoreCase))
                    Settings.Models["gemini"] = "gemini-3.6-flash";

                if (!Settings.Models.TryGetValue("groq", out model) || string.IsNullOrWhiteSpace(model) ||
                    string.Equals(model, "llama-3.3-70b-versatile", StringComparison.OrdinalIgnoreCase))
                    Settings.Models["groq"] = "openai/gpt-oss-120b";

                if (!Settings.Models.ContainsKey("openrouter") || string.IsNullOrWhiteSpace(Settings.Models["openrouter"]))
                    Settings.Models["openrouter"] = "openrouter/auto";

                EnsureCommonDefaults();
                Settings.SchemaVersion = 2;
                changed = true;
            }

            // v2 -> v3: add researched cloud providers and update OMNIX-owned old defaults only.
            if (Settings.SchemaVersion < 3)
            {
                string model;
                if (!Settings.Models.TryGetValue("gemini", out model) || string.IsNullOrWhiteSpace(model) ||
                    string.Equals(model, "gemini-3.6-flash", StringComparison.OrdinalIgnoreCase))
                    Settings.Models["gemini"] = "gemini-3.8-flash";

                if (!Settings.Models.TryGetValue("openrouter", out model) || string.IsNullOrWhiteSpace(model) ||
                    string.Equals(model, "openrouter/auto", StringComparison.OrdinalIgnoreCase))
                    Settings.Models["openrouter"] = "openrouter/free";

                if (!Settings.Models.ContainsKey("mistral"))
                    Settings.Models["mistral"] = "mistral-small-latest";
                if (!Settings.Models.ContainsKey("cerebras"))
                    Settings.Models["cerebras"] = "gpt-oss-120b";

                EnsureCommonDefaults();
                Settings.SchemaVersion = 3;
                changed = true;
            }

            // v3 -> v4: add Hugging Face Inference Providers. Existing users keep every prior
            // provider/model/API-key choice; this migration only introduces the new model slot.
            if (Settings.SchemaVersion < 4)
            {
                if (!Settings.Models.ContainsKey("huggingface") ||
                    string.IsNullOrWhiteSpace(Settings.Models["huggingface"]))
                    Settings.Models["huggingface"] = "openai/gpt-oss-120b:fastest";

                EnsureCommonDefaults();
                Settings.SchemaVersion = 4;
                changed = true;
            }

            // Legacy "confirm every edit" checkbox removed: Ask/Plan/Edit
            // supersede it. Consume+clear the saved flag once (Plan, the
            // default, already confirms every write; an explicit Ask/Edit
            // choice is preserved). Old files load unchanged otherwise.
            if (OmnixSettings.ConsumeLegacyConfirmEveryWrite(Settings))
                changed = true;

            if (Settings.SavedModels == null)
            {
                Settings.SavedModels = new Dictionary<string, List<string>>();
                // Only fill gaps: overwriting a user's explicit delay/locale
                // just because SavedModels was absent loses their choice.
                if (Settings.ExecutionStepDelayMs == 0) Settings.ExecutionStepDelayMs = 350;
                if (string.IsNullOrWhiteSpace(Settings.BusinessLocale))
                    Settings.BusinessLocale = "Afghanistan; Dari; currency AFN";
                changed = true;
            }
            // Current-schema files can still carry null/empty essentials
            // (hand-edited or partially written); heal them every load.
            if (Settings.CustomProvider == null)
            {
                Settings.CustomProvider = new CustomProviderConfig
                {
                    Name = "My Endpoint",
                    BaseUrl = "http://localhost:8080/v1",
                    Model = ""
                };
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(Settings.SelectedProviderId))
            { Settings.SelectedProviderId = "zai"; changed = true; }
            if (string.IsNullOrWhiteSpace(Settings.PreferredLocalProviderId))
            { Settings.PreferredLocalProviderId = "ollama"; changed = true; }
            if (string.IsNullOrWhiteSpace(Settings.UiLanguage))
            { Settings.UiLanguage = "en"; changed = true; }
            // Every load, every schema: numeric ceilings (see ClampLimits).
            if (Settings.ClampLimits()) changed = true;
            return changed;
        }

        private void EnsureCommonDefaults()
        {
            if (!Settings.Models.ContainsKey("gemini")) Settings.Models["gemini"] = "gemini-3.8-flash";
            if (!Settings.Models.ContainsKey("groq")) Settings.Models["groq"] = "openai/gpt-oss-120b";
            if (!Settings.Models.ContainsKey("openrouter")) Settings.Models["openrouter"] = "openrouter/free";
            if (!Settings.Models.ContainsKey("mistral")) Settings.Models["mistral"] = "mistral-small-latest";
            if (!Settings.Models.ContainsKey("huggingface")) Settings.Models["huggingface"] = "openai/gpt-oss-120b:fastest";
            if (!Settings.Models.ContainsKey("cerebras")) Settings.Models["cerebras"] = "gpt-oss-120b";
            if (!Settings.Models.ContainsKey("kilo")) Settings.Models["kilo"] = "kilo-auto/free";
            if (!Settings.Models.ContainsKey("zai")) Settings.Models["zai"] = "glm-4.7-flash";
            if (!Settings.Models.ContainsKey("cohere")) Settings.Models["cohere"] = "command-a-plus-05-2026";
            if (!Settings.Models.ContainsKey("qwen")) Settings.Models["qwen"] = "qwen3.8-flash";
            if (!Settings.Models.ContainsKey("sambanova")) Settings.Models["sambanova"] = "gpt-oss-120b";
            if (!Settings.Models.ContainsKey("nvidia")) Settings.Models["nvidia"] = "nvidia/nemotron-3.5-lightning-30b-a3b";
            if (!Settings.Models.ContainsKey("siliconflow")) Settings.Models["siliconflow"] = "deepseek-ai/DeepSeek-V4-Flash";
            if (!Settings.Models.ContainsKey("cloudflare")) Settings.Models["cloudflare"] = "@cf/openai/gpt-oss-120b";
            if (!Settings.Models.ContainsKey("ollama")) Settings.Models["ollama"] = "";
            if (!Settings.Models.ContainsKey("lmstudio")) Settings.Models["lmstudio"] = "";
            if (!Settings.Models.ContainsKey("custom")) Settings.Models["custom"] = "gpt-4o-mini";

            if (string.IsNullOrWhiteSpace(Settings.PreferredLocalProviderId)) Settings.PreferredLocalProviderId = "ollama";
            // Free-first default matches OmnixSettings.CreateDefaults (Z.ai);
            // Gemini is not offered in Afghanistan, so it must never be the fallback.
            if (string.IsNullOrWhiteSpace(Settings.SelectedProviderId)) Settings.SelectedProviderId = "zai";
            if (string.IsNullOrWhiteSpace(Settings.UiLanguage)) Settings.UiLanguage = "en";

            if (Settings.CustomProvider == null)
            {
                Settings.CustomProvider = new CustomProviderConfig
                {
                    Name = "My Endpoint",
                    BaseUrl = "http://localhost:8080/v1",
                    Model = "gpt-4o-mini"
                };
            }

            Settings.ClampLimits();
        }

        public bool LastSaveSucceeded { get; private set; }

        private static readonly object SaveGate = new object();

        public void Save()
        {
            // Serialize saves in-process: concurrent Save() calls shared one
            // fixed ".tmp" name and could replace each other's half-written
            // settings (losing API keys).
            lock (SaveGate) SaveLocked();
        }

        private void SaveLocked()
        {
            LastSaveSucceeded = false;
            string tmp = null;
            var sensitiveBuffers = new List<byte[]>();
            try
            {
                var dto = new SettingsDto { Settings = Settings };

                lock (_plainKeys)
                {
                    dto.ProtectedKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in _plainKeys)
                    {
                        byte[] plain = Encoding.UTF8.GetBytes(kv.Value ?? "");
                        byte[] prot = null;
                        sensitiveBuffers.Add(plain);
                        try
                        {
                            prot = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                            dto.ProtectedKeys[kv.Key] = Convert.ToBase64String(prot);
                        }
                        finally
                        {
                            if (prot != null) Array.Clear(prot, 0, prot.Length);
                        }
                    }
                }

                string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                byte[] fileBytes = Concat(Magic, Encoding.UTF8.GetBytes(json));
                try
                {
                    using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(fileBytes, 0, fileBytes.Length);
                        stream.Flush(true);
                    }
                }
                finally
                {
                    Array.Clear(fileBytes, 0, fileBytes.Length);
                }

                if (File.Exists(_path))
                {
                    // Same-volume atomic replacement avoids the old delete-then-move window where
                    // an Office/process crash could leave the user with no settings.dat at all.
                    File.Replace(tmp, _path, null);
                }
                else
                {
                    File.Move(tmp, _path);
                }
                tmp = null;
                LastSaveSucceeded = true;
            }
            catch (Exception ex)
            {
                Logger.Error("settings", "Failed to save settings.", ex);
            }
            finally
            {
                foreach (var buffer in sensitiveBuffers)
                {
                    if (buffer != null) Array.Clear(buffer, 0, buffer.Length);
                }
                if (!string.IsNullOrEmpty(tmp))
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }

        public string GetApiKey(string providerId)
        {
            if (string.IsNullOrEmpty(providerId)) return null;
            lock (_plainKeys)
            {
                string v;
                return _plainKeys.TryGetValue(providerId, out v) ? v : null;
            }
        }

        public void SetApiKey(string providerId, string plainKey)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            lock (_plainKeys)
            {
                if (string.IsNullOrEmpty(plainKey)) _plainKeys.Remove(providerId);
                else _plainKeys[providerId] = plainKey;
            }
            Save();
        }

        public bool HasApiKey(string providerId)
        {
            return !string.IsNullOrEmpty(GetApiKey(providerId));
        }

        private void BackupCorrupt(string reason)
        {
            // Deliberately no raw backup copy: a corrupt/legacy settings.dat may
            // contain plaintext API keys, and retaining it would keep them on
            // disk indefinitely. The next Save() overwrites it with DPAPI-only
            // content; the reason is logged for diagnosis.
            Logger.Startup("settings.dat corrupt (" + reason + ") — reset to defaults; raw file not retained (may contain credentials).");
        }

        private static bool StartsWith(byte[] blob, byte[] prefix)
        {
            for (int i = 0; i < prefix.Length; i++)
                if (blob[i] != prefix[i]) return false;
            return true;
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            var r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        private sealed class SettingsDto
        {
            [JsonProperty("settings")]
            public OmnixSettings Settings { get; set; }

            [JsonProperty("protectedKeys")]
            public Dictionary<string, string> ProtectedKeys { get; set; }
        }
    }
}
