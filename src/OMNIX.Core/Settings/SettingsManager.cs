using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Security;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Settings
{
    public enum SettingsChangeSource
    {
        /// <summary>This process saved (possibly adopting other hosts' fields via merge).</summary>
        LocalSave,
        /// <summary>Another Office host (or external writer) changed settings.dat.</summary>
        RemoteReload
    }

    public sealed class SettingsChangedEventArgs : EventArgs
    {
        public SettingsChangedEventArgs(string[] changedFields, SettingsChangeSource source)
        {
            ChangedFields = changedFields ?? new string[0];
            Source = source;
        }

        /// <summary>Top-level field names that changed ("ApiKeys" when the
        /// stored-key set changed). Values are never included.</summary>
        public string[] ChangedFields { get; private set; }
        public SettingsChangeSource Source { get; private set; }

        public bool HasField(string name)
        {
            foreach (string field in ChangedFields)
                if (string.Equals(field, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    /// <summary>Key protection seam. Production: DPAPI CurrentUser
    /// (DpapiSettingsProtector.cs, Windows-only file). Tests inject a fake so
    /// the full cross-process logic runs on any OS; the fake never ships.</summary>
    internal interface ISettingsProtector
    {
        byte[] Protect(byte[] plain);
        byte[] Unprotect(byte[] protectedBytes);
    }

    /// <summary>
    /// Settings + DPAPI-encrypted API keys at %LOCALAPPDATA%\OMNIX\settings.dat,
    /// shared by the Excel, Word and PowerPoint processes.
    ///
    /// Cross-process contract (each host is a separate process with its own
    /// in-memory copy):
    /// - A FileSystemWatcher (plus a 5s stat poll fallback) reloads external
    ///   changes within ~300ms and raises SettingsChanged, so language, mode,
    ///   provider, privacy, theme and keys propagate between hosts without a
    ///   restart. Previously each process loaded once at startup: a
    ///   LocalOnly/Ask choice in Excel left Word still sending to cloud /
    ///   auto-applying writes until restarted.
    /// - Save() re-reads the file under a named cross-process mutex and
    ///   three-way merges (base = last disk state seen, current = in-memory,
    ///   remote = disk now; see SettingsMerge), so a save from a stale host
    ///   can no longer revert other hosts' changes or resurrect/delete keys.
    /// - A corrupt external file never replaces the last good in-memory
    ///   state and is never overwritten by a routine save (the next
    ///   legitimate save from the owning host, or an explicit save after a
    ///   corrupt initial load, recovers it). Corrupt initial load still
    ///   fails safe to AskBeforeSending.
    /// - API keys that fail DPAPI unprotect (profile/credential transient)
    ///   are preserved as opaque ciphertext through saves instead of being
    ///   silently deleted by the next save.
    /// API keys are never stored in plain text and never logged.
    /// </summary>
    public sealed partial class SettingsManager : IDisposable
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OMNIXS01");
        private const int MaxFileBytes = 4 * 1024 * 1024;
        private const int MaxProtectedKeys = 200;
        // Preserved (undecryptable) ciphertext is also bounded: without a
        // cap, a crafted settings.dat with tens of thousands of tiny
        // entries would be carried through every save forever.
        private const int MaxPreservedKeys = 400;
        // Byte budget too: count alone let one multi-MB "preserved"
        // value (or two hosts' unions) bust the 4 MiB file gate and
        // block every save forever. A legitimate DPAPI blob for the
        // 4096-char max key is far below the per-entry cap.
        private const int MaxPreservedValueChars = 16384;
        private const int MaxPreservedTotalChars = 512 * 1024;
        internal const int CurrentSchemaVersion = 6;
        // Real provider keys are far below this. An unbounded paste was
        // stored verbatim: past ~12k chars the protected value exceeds
        // the loader's per-key cap (key silently unavailable next start)
        // and a large enough paste pushes settings.dat past the 4 MB
        // loader gate, bricking every stored key as "corrupt".
        internal const int MaxApiKeyChars = 4096;

        private readonly string _path;
        private readonly ISettingsProtector _protector;
        private readonly bool _watchEnabled;
        private readonly object _gate = new object();

        private readonly Dictionary<string, string> _plainKeys =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Ciphertext we could not unprotect: carried through saves verbatim.
        private Dictionary<string, string> _preservedProtected =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Explicit deletions of preserved (undecryptable) keys: such a
        // key is in neither _plainKeys nor _baseKeys, so ComputePreserved
        // saw "untouched" and carried the ciphertext through every save
        // forever -- the user could never delete it. Tombstones drop it
        // on the next save/reload merge and clear after a successful write.
        private readonly HashSet<string> _deletedPreserved =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Providers the user explicitly cleared in this process:
        // their preserved ciphertext must drop too (an undecryptable
        // key displays empty, so plain-key diff alone never touches it).
        private readonly HashSet<string> _explicitKeyDeletions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _basePreserved =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _clearedPreserved =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Merge base: the disk state this process last loaded or wrote.
        private JObject _baseSettings;
        private Dictionary<string, string> _baseKeys =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string _lastStamp;          // SHA-256 of last known-good file bytes
        private long _lastStatLength = -1;  // poll fallback stat cache
        private long _lastStatTicks;
        private bool _fileExistedAtBase;
        private string _corruptStampAtLoad;
        private string _lastCorruptStampLogged;
        private int _missingReloads;
        private volatile bool _diskCorrupt;
        // Legacy plaintext was found on disk and the purge re-save
        // has not succeeded yet: retry on the next reload instead of
        // leaving plaintext in place forever (the stamp already
        // advanced, so a same-stamp reload used to skip the purge).
        private volatile bool _plaintextPurgePending;
        // Refusal-log dedupe: one log line per (stamp, reason); the
        // suppressed count rides on the next distinct refusal so
        // the monitor keeps the real total without a flood.
        private string _lastRefusalLogged;
        private int _refusalsSuppressed;
        // Key-load aggregate log dedupe by file stamp: ReadDisk runs
        // on every reload/save-merge, so a file whose purge is
        // refused (future schema) re-logged the same counts forever.
        private string _lastKeyLoadLoggedStamp;
        private volatile bool _lastSaveSucceeded;
        private volatile bool _disposed;

        private FileSystemWatcher _watcher;
        private Timer _debounceTimer;
        private Timer _pollTimer;

        // Queued (async) persistence for routine UI toggles: the caller
        // thread snapshots settings+keys (cheap, serialized with UI
        // mutations), a debounce timer then runs the exact same
        // mutex+merge+atomic-write path off the UI thread. A generation
        // counter makes a stale queued snapshot harmless: any synchronous
        // Save/SaveExplicit/SetApiKey supersedes it, so it can never revert
        // a newer explicit save. Privacy/provider/key changes never queue.
        private Timer _queueTimer;
        private JObject _pendingJson;
        private Dictionary<string, string> _pendingKeys;
        private long _pendingGeneration;
        private long _saveGeneration;
        private int _pendingRetries;
        // Incremented whenever a reload advances the merge base.
        // A queued snapshot captured against an older base must not
        // flush after that reload: merge base=remote, current=stale
        // snapshot, remote=remote returns the snapshot wholesale,
        // reverting the other host's endpoint/selection/language
        // and resurrecting its rotated-out key on disk.
        private long _baseVersion;
        private long _pendingBaseVersion;
        private volatile bool _lastSaveRetryable;
        // Ordered SettingsChanged delivery: events are enqueued
        // under _gate in the same order state changed and drained
        // by one thread outside the gate. Raising directly after
        // releasing _gate let a later save's event overtake an
        // earlier one, so handlers saw fields that no longer
        // matched live state.
        private readonly Queue<SettingsChangedEventArgs> _pendingEvents =
            new Queue<SettingsChangedEventArgs>();
        private bool _raisingEvents;

        public OmnixSettings Settings { get; private set; }
        public string SettingsFilePath { get { return _path; } }
        public bool LastSaveSucceeded { get { return _lastSaveSucceeded; } }

        /// <summary>AgentMode in the merge base (last disk state this
        /// process merged). A failed mode save reverts to the more
        /// restrictive of the previous local mode and this base, so a
        /// remote host's Ask tightening merged during the failed save
        /// is never loosened back to Plan in memory.</summary>
        public Tools.AgentMode BaseAgentMode
        {
            get
            {
                lock (_gate)
                {
                    // SettingsJson serializes enums as integers, so the
                    // token is normally a number, not a name: a string
                    // cast threw and the failed-save revert never ran,
                    // leaving the loosened mode live in memory.
                    var token = SettingsMerge.UnwrapStructural(
                        _baseSettings == null ? null
                        : _baseSettings["AgentMode"]);
                    if (token != null &&
                        token.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
                    {
                        long value = (long)token;
                        return value == (long)Tools.AgentMode.Ask
                            ? Tools.AgentMode.Ask
                            : value == (long)Tools.AgentMode.Edit
                                ? Tools.AgentMode.Edit
                                : Tools.AgentMode.Plan;
                    }
                    return Tools.AgentModePolicy.Parse(
                        token == null ? null : token.ToString());
                }
            }
        }

        /// <summary>Privacy/VisionOverride in the merge base, for the
        /// same failed-save rollback as BaseAgentMode: restoring the
        /// pre-apply snapshot undid a remote tightening merged during
        /// the failed save.</summary>
        public PrivacyMode BasePrivacy
        {
            get
            {
                lock (_gate)
                {
                    var token = SettingsMerge.UnwrapStructural(
                        _baseSettings == null ? null
                        : _baseSettings["Privacy"]);
                    long v;
                    if (token != null && long.TryParse(
                            token.ToString(), out v))
                        return v == (long)PrivacyMode.LocalOnly
                            ? PrivacyMode.LocalOnly
                            : v == (long)PrivacyMode.AskBeforeSending
                                ? PrivacyMode.AskBeforeSending
                                : PrivacyMode.CloudAllowed;
                    return PrivacyMode.CloudAllowed;
                }
            }
        }
        public Tools.VisionOverride BaseVisionOverride
        {
            get
            {
                lock (_gate)
                {
                    var token = SettingsMerge.UnwrapStructural(
                        _baseSettings == null ? null
                        : _baseSettings["VisionOverride"]);
                    long v;
                    if (token != null && long.TryParse(
                            token.ToString(), out v))
                        return v == (long)Tools.VisionOverride.No
                            ? Tools.VisionOverride.No
                            : v == (long)Tools.VisionOverride.Yes
                                ? Tools.VisionOverride.Yes
                                : Tools.VisionOverride.Auto;
                    return Tools.VisionOverride.Auto;
                }
            }
        }

        /// <summary>Caller holds _gate. A queued-save snapshot taken
        /// before a cross-host reload must be rebased onto the remote
        /// state before the merge base advances: otherwise the flush
        /// three-way merge (base=remote, current=stale snapshot,
        /// remote=disk) reads every stale field as a deliberate local
        /// edit and resurrects loosened privacy / rotated-or-deleted
        /// keys. Rebasing keeps only the snapshot's diff vs old base.</summary>
        private void RebasePendingSnapshot(JObject remoteJson,
            Dictionary<string, string> remoteKeys)
        {
            if (_pendingJson == null) return;
            _pendingJson = SettingsMerge.MergeSettings(
                _baseSettings, _pendingJson, remoteJson);
            _pendingKeys = SettingsMerge.MergeKeys(
                _baseKeys, _pendingKeys, remoteKeys);
            // Caller advances _baseVersion right after rebasing.
            _pendingBaseVersion = _baseVersion + 1;
        }
        /// <summary>True when settings.dat on disk is currently unreadable/
        /// corrupt and the last good in-memory state is being kept.</summary>
        public bool DiskStateCorrupt { get { return _diskCorrupt; } }

        /// <summary>Raised after effective settings change (local save or
        /// remote reload), outside all locks. Handlers are isolated: one
        /// faulty handler cannot block the rest or the save/reload.</summary>
        public event EventHandler<SettingsChangedEventArgs> SettingsChanged;

        internal SettingsManager(string path, bool enableWatch, ISettingsProtector protector)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException("path");
            if (protector == null) throw new ArgumentNullException("protector");
            _path = path;
            _watchEnabled = enableWatch;
            _protector = protector;
            Settings = OmnixSettings.CreateDefaults();
            // Feature-flag gate reads live settings through this
            // provider (local kill switches apply without restart).
            FeatureFlagGate.RegisterSettingsProvider(
                delegate { return Settings; });
            SweepStaleTmpFiles();
            bool needsPurgeSave = LoadInitial();
            if (_watchEnabled)
            {
                StartWatching();
                // Close the load->watch window: StartWatching snapshots
                // the stat cache, so a file another host wrote between
                // LoadInitial and watcher arming matched the cache and
                // was missed indefinitely (stale CloudAllowed kept
                // sending). One reload now adopts it; stamp equality
                // makes it a no-op when nothing changed.
                ReloadIfChanged();
            }
            // Legacy-plaintext purge / schema migration re-save, as before.
            // Merge-on-save makes this safe against a concurrent host.
            // Routine-grade: an automatic migration/purge must not
            // overwrite a future-schema or corrupt file the guards
            // protect (only a user's explicit Settings save may).
            if (needsPurgeSave) SaveCore(false, null, null, -1);
        }

        // ------------------------------------------------------------ load

        private sealed class ParsedFile
        {
            public bool Missing;
            public bool Corrupt;
            public string CorruptReason;
            public string Stamp;
            public OmnixSettings Settings;
            public Dictionary<string, string> PlainKeys =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> PreservedProtected =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public bool FoundPlaintextKeys;
            public bool Migrated;
            public bool FutureSchema;
            public int SalvagedFields;
        }

        private bool LoadInitial()
        {
            ParsedFile parsed = ReadDisk();
            if (parsed.Missing)
            {
                Settings = OmnixSettings.CreateDefaults();
                _baseSettings = SettingsJson(Settings);
                _baseKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _fileExistedAtBase = false;
                Logger.Startup("settings.dat not found — defaults created (privacy=CloudAllowed)");
                return false;
            }
            if (parsed.Corrupt)
            {
                // Fail safe, never open: corruption may have erased a
                // LocalOnly/AskBeforeSending choice.
                Settings = CorruptDefaults();
                _baseSettings = SettingsJson(Settings);
                _baseKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _fileExistedAtBase = true;
                _corruptStampAtLoad = parsed.Stamp;
                _diskCorrupt = true;
                Logger.Startup("settings.dat corrupt (" + parsed.CorruptReason +
                    ") — fail-safe defaults; raw file not retained in a backup (may contain credentials) " +
                    "and not overwritten until an explicit save.");
                return false;
            }

            Settings = parsed.Settings;
            ReplaceKeys(parsed.PlainKeys, parsed.PreservedProtected);
            _basePreserved = CopyKeys(parsed.PreservedProtected);
            _baseSettings = SettingsJson(parsed.Settings);
            _baseKeys = CopyKeys(parsed.PlainKeys);
            _lastStamp = parsed.Stamp;
            _fileExistedAtBase = true;
            Logger.Startup("settings loaded: provider=" + Settings.SelectedProviderId +
                " privacy=" + Settings.Privacy);
            if (parsed.FoundPlaintextKeys && !parsed.FutureSchema)
                _plaintextPurgePending = true;
            // A newer schema file is never rewritten by this build,
            // even when migration/clamp would change it or it holds
            // a legacy plaintext field: the purge/migration re-save
            // is explicit-grade and would drop unknown newer fields.
            return (parsed.FoundPlaintextKeys || parsed.Migrated) &&
                !parsed.FutureSchema;
        }

        private static OmnixSettings CorruptDefaults()
        {
            var s = OmnixSettings.CreateDefaults();
            s.Privacy = PrivacyMode.AskBeforeSending;
            // Mode fails safe like privacy: a corrupt/deleted file
            // must not loosen a stored Ask (Q&A only, no access) to
            // Plan (reads + confirm-gated writes).
            s.AgentMode = Tools.AgentMode.Ask;
            return s;
        }

        /// <summary>Read + parse settings.dat without touching manager state.
        /// Never throws: every failure is Missing or Corrupt.</summary>
        private ParsedFile ReadDisk()
        {
            var parsed = new ParsedFile();
            byte[] blob;
            try
            {
                if (!File.Exists(_path))
                {
                    parsed.Missing = true;
                    return parsed;
                }
                // Size gate BEFORE reading: a huge/corrupt file must not be
                // allocated whole inside Office.
                if (new FileInfo(_path).Length > MaxFileBytes)
                {
                    parsed.Corrupt = true;
                    parsed.CorruptReason = "oversized";
                    parsed.Stamp = "oversized:" + new FileInfo(_path).Length;
                    return parsed;
                }
                blob = ReadAllBytesShared(_path);
            }
            catch (Exception ex)
            {
                parsed.Corrupt = true;
                parsed.CorruptReason = "unreadable (" + ex.GetType().Name + ")";
                return parsed;
            }

            parsed.Stamp = StampOf(blob);
            try
            {
                if (blob.Length < Magic.Length + 4 || !StartsWith(blob, Magic))
                {
                    parsed.Corrupt = true;
                    parsed.CorruptReason = "bad magic";
                    return parsed;
                }
                string json = Encoding.UTF8.GetString(blob, Magic.Length, blob.Length - Magic.Length);
                // ONE parse of the payload: the DTO and the legacy-key scan
                // both read this tree. Previously the same JSON was parsed
                // twice (DeserializeObject + JObject.Load) on every load,
                // reload and save-merge — pure allocation on the startup
                // path and under the cross-process mutex.
                JObject root;
                using (var reader = new JsonTextReader(new StringReader(json)))
                {
                    reader.MaxDepth = 32;
                    // Match DeserializeObject's date handling: settings
                    // values that look like dates stay strings.
                    reader.DateParseHandling = DateParseHandling.None;
                    // Duplicate keys must not silently last-win: a
                    // torn/hand-edited file with Privacy twice (tight
                    // then loose) loosened privacy on load. Exact
                    // duplicates are a parse error here; case-variant
                    // duplicates are checked below. Both fail safe
                    // as corrupt, file preserved.
                    root = JObject.Load(reader, new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling =
                            DuplicatePropertyNameHandling.Error
                    });
                    // Trailing tokens after the root object mean a torn
                    // or concatenated write; JObject.Load alone ignores
                    // them and would silently accept a damaged file.
                    if (reader.Read())
                    {
                        parsed.Corrupt = true;
                        parsed.CorruptReason = "trailing data";
                        return parsed;
                    }
                }
                if (HasCaseVariantDuplicates(root) ||
                    HasCaseVariantDuplicates(
                        root["settings"] as JObject) ||
                    HasCaseVariantDuplicates(
                        root["Settings"] as JObject))
                {
                    parsed.Corrupt = true;
                    parsed.CorruptReason = "duplicate keys";
                    return parsed;
                }
                // Wrapped safety fields ({value:"Ask"})
                // must normalize before deserializing: a
                // ToObject throw read the whole file as
                // corrupt and loosened Ask to Plan. The
                // settings/protectedKeys containers
                // themselves in {value:{...}} / [{...}]
                // form are the same containers: reading
                // them only as bare JObjects skipped
                // Normalize and crashed ToObject the
                // same way.
                foreach (string containerName in new[]
                         { "settings", "Settings",
                           "protectedKeys", "ProtectedKeys" })
                {
                    JToken container = root[containerName];
                    if (container == null ||
                        container.Type == JTokenType.Null)
                        continue;
                    JObject unwrapped = SettingsMerge
                        .NormalizeSettingsContainer(container);
                    if (unwrapped != null &&
                        !object.ReferenceEquals(
                            unwrapped, container))
                        root[containerName] = unwrapped;
                }
                SettingsMerge.NormalizeStructuralSafetyFields(
                    root["settings"] as JObject ??
                    root["Settings"] as JObject);
                var dto = root.ToObject<SettingsDto>();
                if (dto == null || dto.Settings == null)
                {
                    parsed.Corrupt = true;
                    parsed.CorruptReason = "null payload";
                    return parsed;
                }

                parsed.Settings = dto.Settings;
                parsed.FutureSchema =
                    dto.Settings.SchemaVersion > CurrentSchemaVersion;
                parsed.Migrated = MigrateSettingsIfNeeded(parsed.Settings) ||
                    parsed.SalvagedFields > 0;

                bool foundPlaintext;
                var legacyKeys = LegacyKeyMigration.ExtractPlaintextKeys(root, out foundPlaintext);
                parsed.FoundPlaintextKeys = foundPlaintext;

                if (dto.ProtectedKeys != null)
                {
                    // Aggregate key-load failures into ONE log line below:
                    // a crafted/corrupt settings.dat can carry hundreds of
                    // undecryptable entries, and logging each one meant
                    // hundreds of synchronous bug-document rewrites on the
                    // thread loading settings (ribbon/startup) — an Office
                    // hang from a data file. Counts + first provider keep
                    // the evidence without the flood.
                    int invalidBase64 = 0, unprotectFailed = 0, preservedDropped = 0;
                    int rawMigrated = 0, rawDropped = 0, invalidPlain = 0;
                    string firstFailureProvider = null;
                    Exception firstUnprotectError = null;
                    // Decrypt attempts are bounded against a crafted
                    // file, but only SUCCESSFULLY decrypted keys
                    // count toward the 200 cap: preserved entries
                    // (another user's ciphertext, written first)
                    // used to consume the budget and demote the
                    // owner's own valid keys to unavailable.
                    int budget = MaxProtectedKeys * 2;
                    // Normalize provider ids at load: a padded
                    // " groq " entry was stored verbatim while every
                    // lookup trims, so the key read as unconfigured,
                    // a second entry accumulated beside it, and a
                    // padded preserved entry could never be cleared.
                    // Canonical exact id wins over padded/case
                    // duplicates; otherwise first entry wins
                    // (net0837: padded " groq " before "GROQ").
                    var normalizedKeys =
                        new Dictionary<string, string>(
                            StringComparer.OrdinalIgnoreCase);
                    var normalizedScore =
                        new Dictionary<string, int>(
                            StringComparer.OrdinalIgnoreCase);
                    int duplicateKeyIds = 0;
                    foreach (var entry in dto.ProtectedKeys)
                    {
                        string id = entry.Key == null
                            ? null : entry.Key.Trim();
                        if (string.IsNullOrEmpty(id))
                        {
                            string v = entry.Value == null
                                ? null : entry.Value.Trim();
                            if (LegacyKeyMigration.LooksLikePlaintextKey(v) ||
                                LegacyKeyMigration.HasKnownKeyPrefix(v))
                                parsed.FoundPlaintextKeys = true;
                            duplicateKeyIds++;
                            continue;
                        }
                        int score =
                            (id == id.ToLowerInvariant() ? 2 : 0) +
                            (entry.Key == id ? 1 : 0);
                        int existingScore;
                        if (normalizedScore.TryGetValue(id, out existingScore))
                        {
                            duplicateKeyIds++;
                            if (score <= existingScore) continue;
                        }
                        normalizedScore[id] = score;
                        normalizedKeys[id] = entry.Value;
                    }
                    if (duplicateKeyIds > 0)
                        Logger.Error("settings",
                            "Stored API keys: " + duplicateKeyIds +
                            " duplicate/padded provider id(s) normalized " +
                            "at load (exact id kept).", null);
                    foreach (var kv in normalizedKeys
                        .OrderByDescending(e => e.Value != null &&
                            e.Value.TrimStart().StartsWith("dpapi1:",
                                StringComparison.Ordinal)))
                    {
                        // Raw plaintext parked in protectedKeys (hand
                        // edit / foreign writer): migrate it into the
                        // DPAPI store and purge the plaintext via the
                        // FoundPlaintextKeys re-save. Previously a
                        // non-base64 raw key was dropped in memory but
                        // left on disk forever (no purge trigger), and
                        // a base64-alphabet raw key (AIza...) was
                        // preserved verbatim on every save as if it
                        // were another user's ciphertext.
                        string rawValue = kv.Value == null ? null : kv.Value.Trim();
                        // Padded provider id (" groq ") was stored
                        // verbatim while GetApiKey trims its lookup:
                        // the key was invisible and re-saved forever
                        // as an orphan. Trim like every other id.
                        string providerId = kv.Key == null ? null : kv.Key.Trim();
                        if (providerId == null || providerId.Length == 0 ||
                            providerId.Length > 64 || kv.Value == null)
                        {
                            // Unusable id: the entry can never be
                            // loaded, and a raw key under it stayed
                            // plaintext on disk forever because no
                            // purge re-save was ever flagged (the
                            // entry only vanished if some unrelated
                            // save happened). Flag the purge so the
                            // re-save drops it now.
                            if (kv.Value != null)
                                parsed.FoundPlaintextKeys = true;
                            continue;
                        }
                        // A raw key written into the protected store
                        // (hand edit / foreign tool) is plaintext:
                        // migrate it into DPAPI storage via the purge
                        // re-save, never preserve it verbatim as
                        // "ciphertext" (plaintext on disk forever, key
                        // unusable). Checked before the budget/cap
                        // paths so no cap can leave it in place; over
                        // the key cap it is dropped, not preserved.
                        // Ciphertext wins over shape heuristics: a
                        // short unmarked base64 value can be legacy
                        // ciphertext (pre-dpapi1: saves) whose shape
                        // also matches the unknown-prefix raw-key
                        // heuristic. If it actually unprotects to a
                        // usable key it IS ciphertext; only a
                        // failed unprotect proves it raw plaintext.
                        if (rawValue != null &&
                            rawValue.Length <= 16384 &&
                            rawValue.IndexOfAny(new[] { '<', '>', '-',
                                '_', '.', '~', ':', ' ' }) < 0 &&
                            !parsed.PlainKeys.ContainsKey(providerId) &&
                            parsed.PlainKeys.Count < MaxProtectedKeys)
                        {
                            byte[] cipher;
                            if (LegacyKeyMigration.TryDecodeBase64Loose(
                                    rawValue, out cipher))
                            {
                                try
                                {
                                    byte[] plain =
                                        _protector.Unprotect(cipher);
                                    try
                                    {
                                        string key = Encoding.UTF8
                                            .GetString(plain);
                                        if (!string.IsNullOrWhiteSpace(key) &&
                                            key.Length <= MaxApiKeyChars &&
                                            !ContainsControlChar(key))
                                        {
                                            parsed.PlainKeys[providerId] =
                                                key;
                                            continue;
                                        }
                                    }
                                    finally
                                    {
                                        Array.Clear(plain, 0,
                                            plain.Length);
                                    }
                                }
                                catch { /* not ciphertext: raw path */ }
                                finally
                                {
                                    Array.Clear(cipher, 0, cipher.Length);
                                }
                            }
                        }
                        if ((LegacyKeyMigration.LooksLikeRawApiKey(kv.Value) ||
                            (LegacyKeyMigration.LooksLikePlaintextKey(kv.Value) &&
                             LegacyKeyMigration.HasOnlyKeyCharset(rawValue) &&
                             kv.Value.IndexOfAny(new[] { '<', '>', '-', '_', '.', '~' }) >= 0)) &&
                            !LegacyKeyMigration.IsDpapiBlobValue(kv.Value))
                        {
                            parsed.FoundPlaintextKeys = true;
                            if (!parsed.PlainKeys.ContainsKey(providerId) &&
                                parsed.PlainKeys.Count < MaxProtectedKeys)
                            {
                                if (!parsed.PlainKeys.ContainsKey(providerId))
                                {
                                    parsed.PlainKeys[providerId] = rawValue;
                                    rawMigrated++;
                                }
                                else rawDropped++;
                            }
                            else rawDropped++;
                            continue;
                        }
                        // Oversized base64 (>4096) may be a real
                        // max-size key's ciphertext (DPAPI prefix
                        // or not): let Unprotect decide below; only
                        // a failed unprotect proves it raw.
                        if ((kv.Value.Length <= 4096 ||
                             kv.Value.IndexOfAny(new[] { '-', '_', '.', '~' }) >= 0) &&
                            LegacyKeyMigration.HasRawKeyPrefix(kv.Value))
                        {
                            // Known key prefix, unusable shape
                            // (oversized/truncated paste): plaintext
                            // that must not linger; drop + purge.
                            parsed.FoundPlaintextKeys = true;
                            rawDropped++;
                            continue;
                        }
                        bool marked = rawValue != null &&
                            rawValue.StartsWith("dpapi1:",
                                StringComparison.Ordinal);
                        bool dpapiShaped = marked ||
                            LegacyKeyMigration.IsDpapiBlobValue(rawValue);
                        if (!dpapiShaped)
                        {
                            // Not ciphertext by structure. A plausible
                            // raw key (key charset only) is plaintext:
                            // purge it, preserving kept it on disk
                            // forever. A value outside the key charset
                            // (invalid base64, future format) cannot be
                            // a sendable key: preserve it verbatim and
                            // unavailable rather than silently deleting
                            // a stored entry on a routine save (net1937).
                            if (!LegacyKeyMigration.HasOnlyKeyCharset(rawValue))
                            {
                                if (!PreserveProtected(parsed, providerId, kv.Value))
                                    preservedDropped++;
                            }
                            else
                                parsed.FoundPlaintextKeys = true;
                            invalidBase64++;
                            if (firstFailureProvider == null)
                                firstFailureProvider = providerId;
                            continue;
                        }
                        if (kv.Value.Length > 16384)
                        {
                            // Oversized dpapi1:-marked value whose
                            // payload decodes to printable ASCII is
                            // base64 plaintext wearing the marker:
                            // purge, never preserve verbatim forever.
                            byte[] oversizedBytes;
                            if (kv.Value.Length > 16384 && marked &&
                                LegacyKeyMigration.TryDecodeBase64Loose(
                                    kv.Value, out oversizedBytes))
                            {
                                bool printable = IsPrintableAscii(oversizedBytes);
                                Array.Clear(oversizedBytes, 0, oversizedBytes.Length);
                                if (printable)
                                {
                                    parsed.FoundPlaintextKeys = true;
                                    invalidBase64++;
                                    continue;
                                }
                            }
                            // Oversized ciphertext: preserve verbatim
                            // instead of deleting on the next save
                            // (bounded by MaxPreservedKeys). Preserved
                            // entries do NOT consume the decrypt budget:
                            // 199 foreign blobs once starved every real
                            // key behind them, permanently.
                            if (!PreserveProtected(parsed, providerId, kv.Value))
                                preservedDropped++;
                            continue;
                        }
                        if (--budget < 0 ||
                            parsed.PlainKeys.Count >= MaxProtectedKeys)
                        {
                            if (!PreserveProtected(parsed, providerId, kv.Value))
                                preservedDropped++;
                            continue;
                        }
                        byte[] prot;
                        if (!LegacyKeyMigration.TryDecodeBase64Loose(
                                kv.Value, out prot))
                        {
                            // Preserve verbatim like an unprotect
                            // failure: the value may be recoverable
                            // (hand-edited / future format) and a
                            // routine save must never silently
                            // delete a stored key.
                            if (!PreserveProtected(parsed, kv.Key, kv.Value))
                                preservedDropped++;
                            invalidBase64++;
                            if (firstFailureProvider == null)
                                firstFailureProvider = providerId;
                            continue;
                        }
                        try
                        {
                            byte[] plain = _protector.Unprotect(prot);
                            try
                            {
                                string key = Encoding.UTF8.GetString(plain);
                                // Decrypted but unusable (empty,
                                // control chars, over the stored-key
                                // cap): SetApiKey would reject it, so
                                // loading it only produced a masked
                                // "key present" that could never be
                                // sent. Drop + count; the ciphertext
                                // is not preserved because it decrypted
                                // fine — its content is the problem.
                                // Case-duplicate ids: first wins,
                                // never silently overwrite (net0837).
                                if (string.IsNullOrWhiteSpace(key) ||
                                    key.Length > MaxApiKeyChars ||
                                    ContainsControlChar(key))
                                {
                                    invalidPlain++;
                                    if (firstFailureProvider == null)
                                        firstFailureProvider = providerId;
                                }
                                else if (!parsed.PlainKeys.ContainsKey(providerId))
                                    parsed.PlainKeys[providerId] = key;
                            }
                            finally { Array.Clear(plain, 0, plain.Length); }
                        }
                        catch (Exception ex)
                        {
                            // dpapi1: + base64(plaintext) decodes fine
                            // and fails unprotect; preserving it kept
                            // a trivially recoverable secret on disk
                            // forever. Printable-ASCII payload = the
                            // key itself: migrate it into the DPAPI
                            // store and purge via FoundPlaintextKeys.
                            // Real DPAPI ciphertext is binary (net0507).
                            if (marked && IsPrintableAscii(prot) &&
                                prot.Length <= MaxApiKeyChars)
                            {
                                parsed.FoundPlaintextKeys = true;
                                if (!parsed.PlainKeys.ContainsKey(providerId) &&
                                    parsed.PlainKeys.Count +
                                        parsed.PreservedProtected.Count < MaxProtectedKeys)
                                {
                                    if (!parsed.PlainKeys.ContainsKey(providerId))
                                    {
                                        parsed.PlainKeys[providerId] =
                                            Encoding.UTF8.GetString(prot);
                                        rawMigrated++;
                                    }
                                    else rawDropped++;
                                }
                                else rawDropped++;
                                continue;
                            }
                            if (LegacyKeyMigration.HasRawKeyPrefix(kv.Value))
                            {
                                parsed.FoundPlaintextKeys = true;
                                rawDropped++;
                                continue;
                            }
                            if (LooksLikeRawKey(kv.Value) &&
                                !LegacyKeyMigration.IsDpapiBlobValue(kv.Value))
                            {
                                parsed.PlainKeys[providerId] = kv.Value.Trim();
                                parsed.FoundPlaintextKeys = true;
                                continue;
                            }
                            // DPAPI transient (profile not loaded, credential
                            // store hiccup): keep the ciphertext so a later
                            // save cannot permanently delete the key.
                            if (!PreserveProtected(parsed, providerId,
                                    marked ? kv.Value
                                        : "dpapi1:" + Convert.ToBase64String(prot)))
                                preservedDropped++;
                            unprotectFailed++;
                            if (firstFailureProvider == null) firstFailureProvider = providerId;
                            if (firstUnprotectError == null) firstUnprotectError = ex;
                        }
                        finally { Array.Clear(prot, 0, prot.Length); }
                    }
                    if (invalidBase64 + unprotectFailed + preservedDropped +
                        rawMigrated + rawDropped + invalidPlain > 0 &&
                        parsed.Stamp != _lastKeyLoadLoggedStamp)
                    {
                        _lastKeyLoadLoggedStamp = parsed.Stamp;
                        Logger.Error("settings",
                            "Stored API keys: " + unprotectFailed +
                            " could not be unprotected (ciphertext preserved, " +
                            "unavailable this session), " + invalidBase64 +
                            " invalid base64 (ciphertext preserved, unavailable this session), " + preservedDropped +
                            " preserved entries over cap (dropped); first " +
                            "affected provider '" + firstFailureProvider + "'.",
                            firstUnprotectError);
                    }
                }
                int legacyDroppedOverCap = 0;
                foreach (var kv in legacyKeys)
                {
                    // Same stored-key rules as SetApiKey: the legacy
                    // scan accepts up to 8192 chars, but a key over
                    // MaxApiKeyChars (or with control chars) can
                    // never be sent; migrating it into DPAPI storage
                    // only deferred the failure. It is still purged
                    // from disk by the re-save (found flag is set).
                    // Already-loaded protected/preserved keys win
                    // over a legacy plaintext duplicate.
                    string legacyId = kv.Key == null ? null : kv.Key.Trim();
                    if (string.IsNullOrEmpty(legacyId) ||
                        legacyId.Length > 64 ||
                        string.IsNullOrWhiteSpace(kv.Value) ||
                        kv.Value.Length > MaxApiKeyChars ||
                        ContainsControlChar(kv.Value) ||
                        parsed.PlainKeys.ContainsKey(legacyId) ||
                        parsed.PreservedProtected.ContainsKey(legacyId))
                        continue;
                    if (!parsed.PlainKeys.ContainsKey(legacyId) &&
                        !parsed.PreservedProtected.ContainsKey(legacyId))
                    {
                        // Same cap the protectedKeys loader enforces:
                        // migrating >200 legacy keys wrote them all,
                        // then the next restart decrypted only the
                        // first 200 and left the rest preserved-but-
                        // unavailable forever (partial loss after
                        // restart, uncounted). Cap here and count
                        // the drop in the monitor instead.
                        if (parsed.PlainKeys.Count >= MaxProtectedKeys)
                            legacyDroppedOverCap++;
                        else parsed.PlainKeys[legacyId] = kv.Value;
                    }
                }
                if (legacyDroppedOverCap > 0 &&
                    parsed.Stamp != _lastKeyLoadLoggedStamp)
                {
                    _lastKeyLoadLoggedStamp = parsed.Stamp;
                    Logger.Error("settings",
                        "Legacy plaintext keys over the " +
                        MaxProtectedKeys + "-key cap dropped: " +
                        legacyDroppedOverCap +
                        " (re-enter them in Settings).", null);
                }
                return parsed;
            }
            catch (Exception ex)
            {
                parsed.Corrupt = true;
                parsed.CorruptReason = "parse failed (" + ex.GetType().Name + ")";
                parsed.Settings = null;
                return parsed;
            }
            finally
            {
                Array.Clear(blob, 0, blob.Length);
            }
        }

        // {"Privacy":2,"privacy":1} deserializes last-wins
        // (case-insensitive property matching), silently loosening
        // the tightened value. Dictionary sections (Models etc.)
        // are normalized elsewhere and not checked here.
        private static bool HasCaseVariantDuplicates(JObject obj)
        {
            if (obj == null) return false;
            var seen = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var property in obj.Properties())
                if (!seen.Add(property.Name)) return true;
            return false;
        }

        /// <returns>False when the preserved cap dropped the entry
        /// (caller aggregates the count into one log line).</returns>
        // One type-mismatched field ("Privacy":true,
        // "HistoryMaxMessages":"many", a non-string protectedKeys
        // value) used to brick the whole file: fail-safe defaults,
        // no keys, and the only recovery overwrote the valid key
        // blobs. Drop just the offending field (enum defaults fail
        // safe: Privacy=LocalOnly, AgentMode=Plan) and retry.
        private static SettingsDto SalvageDto(JObject root, ParsedFile parsed)
        {
            // A boolean enum value converts silently (true -> 1 =
            // CloudAllowed/Edit): drop non-numeric/non-string enum
            // fields so they fall back to fail-safe defaults.
            var settingsObj = root != null ? root["settings"] as JObject : null;
            if (settingsObj != null)
                foreach (string enumField in new[]
                    { "Privacy", "Theme", "AgentMode", "VisionOverride" })
                {
                    JToken token = settingsObj[enumField];
                    if (token != null &&
                        token.Type != JTokenType.Integer &&
                        token.Type != JTokenType.String &&
                        token.Type != JTokenType.Null)
                    {
                        settingsObj.Remove(enumField);
                        parsed.SalvagedFields++;
                    }
                }
            for (int attempt = 0; attempt < 16; attempt++)
            {
                try { return root.ToObject<SettingsDto>(); }
                catch (JsonSerializationException ex)
                {
                    if (!DropOffendingField(root, ex.Path)) throw;
                    parsed.SalvagedFields++;
                }
                catch (JsonReaderException ex)
                {
                    // "Could not convert string to integer" surfaces
                    // as a reader exception, also carrying Path.
                    if (!DropOffendingField(root, ex.Path)) throw;
                    parsed.SalvagedFields++;
                }
            }
            return root.ToObject<SettingsDto>();
        }

        private static bool DropOffendingField(JObject root, string path)
        {
            if (root == null || string.IsNullOrEmpty(path)) return false;
            string[] parts = path.Split('.');
            if (parts.Length < 2) return false;
            var parent = root[parts[0]] as JObject;
            if (parent == null) return false;
            string field = parts[1];
            int bracket = field.IndexOf('[');
            if (bracket >= 0) field = field.Substring(0, bracket);
            if (field.Length == 0 || parent[field] == null) return false;
            parent.Remove(field);
            return true;
        }

        // A preserved blob is re-serialized on every save: one
        // ~3.9MB entry (or many large ones) pushed the file past
        // the write gate and made EVERY future save fail forever,
        // with no UI path to clear an unknown-provider entry.
        // Bound each entry and the aggregate preserved size
        // (MaxPreservedValueChars/MaxPreservedTotalChars above).

        private static bool PreserveProtected(ParsedFile parsed, string provider, string value)
        {
            if (value == null || value.Length > MaxPreservedValueChars)
                return false;
            if (!parsed.PreservedProtected.ContainsKey(provider) &&
                parsed.PreservedProtected.Count >= MaxPreservedKeys)
                return false;
            long total = value.Length;
            foreach (var kv in parsed.PreservedProtected)
                if (!string.Equals(kv.Key, provider,
                        StringComparison.OrdinalIgnoreCase))
                    total += kv.Value != null ? kv.Value.Length : 0;
            if (total > MaxPreservedTotalChars) return false;
            parsed.PreservedProtected[provider] = value;
            return true;
        }

        /// <summary>Drop preserved entries past the byte budget
        /// (per-entry and aggregate), keeping first-seen order. Used
        /// on the two-host union, where each side alone was in
        /// budget but the union busts the file-size gate.</summary>
        private static void EnforcePreservedBudget(
            Dictionary<string, string> preserved)
        {
            long total = 0;
            var drop = new List<string>();
            foreach (var kv in preserved)
            {
                int length = kv.Value != null ? kv.Value.Length : 0;
                if (length > MaxPreservedValueChars ||
                    total + length > MaxPreservedTotalChars)
                    drop.Add(kv.Key);
                else
                    total += length;
            }
            foreach (string provider in drop) preserved.Remove(provider);
        }

        private static byte[] ReadAllBytesShared(string path)
        {
            // FileShare.ReadWrite|Delete so a concurrent atomic Replace in
            // another host is not blocked by our read (the cross-process
            // mutex is the primary guard; this is belt-and-braces for
            // writers that do not take it, e.g. an older build).
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length > MaxFileBytes)
                    throw new InvalidDataException("oversized");
                var bytes = new byte[stream.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read == 0) break;
                    offset += read;
                }
                if (offset != bytes.Length) Array.Resize(ref bytes, offset);
                return bytes;
            }
        }

        // ------------------------------------------------------------ save

        public void Save()
        {
            SaveCore(false, null, null, -1);
        }

        /// <summary>Queue a routine settings change for debounced
        /// background persistence (mode/speed/language/theme toggles), so a
        /// contended cross-process mutex or slow disk cannot freeze Office
        /// on a UI click. Snapshot is taken here, on the caller thread;
        /// merge/write happen on a timer thread through the identical
        /// SaveLocked path. Coalesces bursts into one write. Flush with
        /// FlushPendingSave() on shutdown; a crash inside the debounce
        /// window can lose only this routine toggle.</summary>
        public void QueueSave()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _pendingJson = SettingsJson(Settings);
                _pendingKeys = CopyKeys(_plainKeys);
                _pendingGeneration = ++_saveGeneration;
                _pendingBaseVersion = _baseVersion;
                _pendingRetries = 0;
                if (_queueTimer == null)
                    _queueTimer = new Timer(delegate { FlushPendingSave(); }, null,
                        Timeout.Infinite, Timeout.Infinite);
                try { _queueTimer.Change(400, Timeout.Infinite); } catch { }
            }
        }

        /// <summary>Persist a queued save now (shutdown, tests). No-op when
        /// nothing is queued or a synchronous save already superseded it.</summary>
        public void FlushPendingSave()
        {
            JObject json;
            Dictionary<string, string> keys;
            long generation;
            long baseVersion;
            lock (_gate)
            {
                if (_pendingJson == null) return;
                json = _pendingJson;
                keys = _pendingKeys;
                generation = _pendingGeneration;
                baseVersion = _pendingBaseVersion;
                _pendingJson = null;
                _pendingKeys = null;
                if (_queueTimer != null)
                {
                    try { _queueTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                }
            }
            if (SaveCore(false, json, keys, generation, baseVersion)) return;
            // A failed queued save (mutex contention, corrupt/newer
            // remote, write refusal) must not silently drop the
            // toggle: restore the snapshot as pending and retry with
            // bounded backoff. After the cap it stays pending for
            // the Dispose flush / a later explicit save. A newer
            // queued or synchronous save supersedes it as before.
            lock (_gate)
            {
                if (_disposed || _pendingJson != null ||
                    generation != _saveGeneration)
                    return;
                _pendingJson = json;
                _pendingKeys = keys;
                _pendingGeneration = generation;
                _pendingBaseVersion = baseVersion;
                _pendingRetries++;
                // Refusals (corrupt/newer-schema) are not retryable:
                // stay pending for Dispose/explicit save, no timer.
                if (_lastSaveRetryable &&
                    _pendingRetries <= 5 && _queueTimer != null)
                {
                    int delay = _pendingRetries == 1 ? 1000 :
                        _pendingRetries == 2 ? 2000 :
                        _pendingRetries == 3 ? 5000 :
                        _pendingRetries == 4 ? 15000 : 30000;
                    try { _queueTimer.Change(delay, Timeout.Infinite); }
                    catch { }
                }
            }
        }

        internal bool HasPendingQueuedSave
        {
            get { lock (_gate) return _pendingJson != null; }
        }

        /// <summary>Explicit user save (Settings page Save button). Unlike a
        /// routine save (mode/speed toggle, model click), this may overwrite a
        /// corrupt settings.dat with the last good in-memory state — that is
        /// the recovery path when the file was damaged externally.</summary>
        public void SaveExplicit()
        {
            SaveCore(true, null, null, -1);
        }

        // snapshotJson/snapshotKeys: queued-save state captured on the
        // caller thread; null means read live state (synchronous save).
        // generation >= 0: queued save, skipped when superseded.
        /// <returns>True when written, or when disposed/superseded
        /// (nothing to retry); false on a real save failure.</returns>
        private bool SaveCore(bool explicitUserSave, JObject snapshotJson,
            Dictionary<string, string> snapshotKeys, long generation,
            long snapshotBaseVersion = -1)
        {
            SettingsChangedEventArgs pending = null;
            bool succeeded;
            lock (_gate)
            {
                // Disposed/superseded: no stale success (net2307).
                _lastSaveSucceeded = false;
                if (_disposed) return true;
                if (generation >= 0)
                {
                    if (generation != _saveGeneration) return true; // superseded
                    // Snapshot captured against an older merge base
                    // and never rebased (reload rebases + advances
                    // _pendingBaseVersion): flushing it would read
                    // every stale field as a deliberate local edit.
                    if (snapshotBaseVersion >= 0 &&
                        snapshotBaseVersion != _baseVersion) return true;
                }
                else
                {
                    // Synchronous save reads live state (which includes any
                    // queued toggle): cancel the queued snapshot so it can
                    // never revert this newer save.
                    _saveGeneration++;
                    _pendingJson = null;
                    _pendingKeys = null;
                    if (_queueTimer != null)
                    {
                        try { _queueTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                    }
                }
                _lastSaveSucceeded = false;
                _lastSaveRetryable = false;
                using (var mutex = AcquireCrossProcessMutex(3000))
                {
                    if (mutex == null)
                    {
                        _lastSaveRetryable = true;
                        RuntimeDiagnosticJournal.Settings(
                            "settings_save", "skipped_lock_held", null,
                            null);
                        Logger.Error("settings",
                            "Save skipped: another OMNIX host holds the settings lock.", null);
                        return false;
                    }
                    pending = SaveLocked(explicitUserSave, snapshotJson, snapshotKeys);
                }
                succeeded = _lastSaveSucceeded;
            }
            RaiseSettingsChanged(pending);
            return succeeded;
        }

        // Raw-key shape vs DPAPI blob: blobs are long base64 with
        // +/=; provider keys are short, spaceless, prefix/charset
        // shaped. Only such values migrate out of protectedKeys.
        private static bool LooksLikeRawKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            if (v.Length < 8 || v.Length > 200) return false;
            if (v.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '+', '/' }) >= 0)
                return false;
            string[] prefixes = { "sk-", "sk_", "gsk_", "xai-", "hf_",
                "nvapi-", "AIza", "ghp_", "github_pat_", "xoxb-",
                "AQ.", "AKIA", "ASIA" };
            foreach (string prefix in prefixes)
                if (v.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            // Dotted id.secret (Z.ai) or plain opaque token without
            // base64 padding.
            if (v.IndexOf('=') >= 0) return false;
            foreach (char c in v)
                if (!char.IsLetterOrDigit(c) && c != '-' && c != '_' &&
                    c != '.')
                    return false;
            return v.IndexOf('-') >= 0 || v.IndexOf('_') >= 0 ||
                v.IndexOf('.') >= 0;
        }

        private static bool IsPrintableAscii(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 8) return false;
            foreach (byte b in bytes)
                if (b < 0x21 || b > 0x7e) return false;
            return true;
        }

        /// <summary>Log a save refusal once per (file stamp, reason).
        /// Routine toggles against a future-schema/corrupt file each
        /// re-logged the identical refusal (a bug-document rewrite
        /// per click); repeats are counted and reported on the next
        /// distinct refusal. Caller holds _gate.</summary>
        private void LogSaveRefused(string stamp, string reason, string message)
        {
            string key = (stamp ?? "") + "|" + reason;
            if (key == _lastRefusalLogged)
            {
                _refusalsSuppressed++;
                return;
            }
            _lastRefusalLogged = key;
            if (_refusalsSuppressed > 0)
            {
                message += " (" + _refusalsSuppressed +
                    " identical refusals suppressed since the last log.)";
                _refusalsSuppressed = 0;
            }
            Logger.Error("settings", message, null);
        }

        // Enqueue in state-change order, drain outside _gate.
        private void RaiseSettingsChanged(SettingsChangedEventArgs args)
        {
            if (args == null) return;
            lock (_gate) { _pendingEvents.Enqueue(args); }
            DrainSettingsEvents();
        }

        /// <summary>Caller holds _gate and the cross-process mutex.</summary>
        private SettingsChangedEventArgs SaveLocked(bool explicitUserSave,
            JObject snapshotJson, Dictionary<string, string> snapshotKeys,
            bool retriedMissing = false)
        {
            ParsedFile remote = ReadDisk();
            JObject remoteJson;
            Dictionary<string, string> remoteKeys;
            Dictionary<string, string> remotePreserved;

            if (remote.Corrupt)
            {
                _diskCorrupt = true;
                // Explicit save ONLY, including corrupt-at-load:
                // allowing any routine save there let a mode toggle
                // or pane resize overwrite the corrupt file with
                // fail-safe defaults, destroying stored keys it may
                // still hold, with no warning shown.
                bool mayOverwrite = explicitUserSave;
                if (!mayOverwrite)
                {
                    // Never destroy a file we cannot parse: it may hold the
                    // only copy of another host's keys/settings, and the
                    // corruption may be transient. Keep last good state.
                    LogSaveRefused(remote.Stamp, "corrupt",
                        "Save refused: settings.dat is corrupt (" +
                        remote.CorruptReason + "); keeping last good in-memory settings.");
                    RuntimeDiagnosticJournal.Settings(
                        "settings_save", "refused_corrupt", null,
                        "reason=" + remote.CorruptReason);
                    return null;
                }
                // Corrupt at initial load and unchanged since: this explicit
                // save is the recovery path.
                remoteJson = _baseSettings;
                remoteKeys = _baseKeys;
                // Mirror the base preserved set like base settings/keys:
                // an empty remotePreserved made ComputePreserved refuse
                // to re-add entries that were in _basePreserved, so an
                // explicit recovery save permanently deleted undecryptable
                // DPAPI ciphertext that had loaded fine before the file
                // was externally corrupted. Clear tombstones still win
                // inside ComputePreserved.
                remotePreserved = CopyKeys(_basePreserved);
            }
            else if (remote.Missing && _fileExistedAtBase &&
                !retriedMissing)
            {
                // A non-atomic external replace (sync/backup tool
                // delete+create) leaves a brief gap; a save flushing
                // inside it reset untouched fields and deleted every
                // untouched key, permanently. Reload debounces
                // deletion over 2 passes -- give the replacement a
                // short window to appear, then re-read once.
                for (int i = 0; i < 10 && !File.Exists(_path); i++)
                    Thread.Sleep(50);
                if (File.Exists(_path))
                    return SaveLocked(explicitUserSave, snapshotJson,
                        snapshotKeys, true);
                remoteJson = SettingsJson(CorruptDefaults());
                remoteKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                remotePreserved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else if (remote.Missing)
            {
                // Deleted externally (or first run). Merge against fail-safe
                // defaults so a deletion that wiped keys/privacy is honoured
                // for fields this process did not just change, instead of a
                // stale host resurrecting everything on its next toggle.
                remoteJson = _fileExistedAtBase
                    ? SettingsJson(CorruptDefaults())
                    : _baseSettings;
                remoteKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                remotePreserved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                _diskCorrupt = false;
                remoteJson = SettingsJson(remote.Settings);
                remoteKeys = remote.PlainKeys;
                remotePreserved = remote.PreservedProtected;
            }

            if (!explicitUserSave && !remote.Corrupt && !remote.Missing &&
                remote.Settings != null &&
                remote.Settings.SchemaVersion > CurrentSchemaVersion)
            {
                // A newer OMNIX wrote this file. This build's DTO drops
                // fields it does not know, so a routine toggle save here
                // would silently delete the newer build's settings (and
                // possibly its privacy semantics). Refuse routine saves;
                // an explicit Settings-page save is the user's choice.
                LogSaveRefused(remote.Stamp, "future-schema",
                    "Save refused: settings.dat schema " +
                    remote.Settings.SchemaVersion + " is newer than this build (" +
                    CurrentSchemaVersion + "); keeping it untouched.");
                RuntimeDiagnosticJournal.Settings(
                    "settings_save", "refused_newer_schema", null,
                    "diskSchema=" + remote.Settings.SchemaVersion +
                    ";buildSchema=" + CurrentSchemaVersion);
                return null;
            }

            JObject currentJson = snapshotJson ?? SettingsJson(Settings);
            Dictionary<string, string> currentKeys = snapshotKeys ?? _plainKeys;
            JObject mergedJson = SettingsMerge.MergeSettings(_baseSettings, currentJson, remoteJson);
            Dictionary<string, string> mergedKeys =
                SettingsMerge.MergeKeys(_baseKeys, currentKeys, remoteKeys);
            int queuedKeyDeletions = 0;
            if (snapshotKeys != null)
            {
                // Key cleared live after the queued snapshot: the
                // snapshot must not write it back to disk (another host
                // or a restart would resurrect the revoked key).
                foreach (string provider in
                    new List<string>(snapshotKeys.Keys))
                    if (!_plainKeys.ContainsKey(provider) &&
                        mergedKeys.Remove(provider))
                        queuedKeyDeletions++;
            }
            Dictionary<string, string> preserved =
                ComputePreserved(remotePreserved, mergedKeys,
                    snapshotJson != null ? _plainKeys : currentKeys,
                    !remote.Corrupt && !remote.Missing);

            OmnixSettings mergedSettings = mergedJson.ToObject<OmnixSettings>() ??
                CorruptDefaults();
            MigrateSettingsIfNeeded(mergedSettings);
            mergedJson = SettingsJson(mergedSettings);
            if (snapshotJson != null)
            {
                // Post-snapshot live safety tightening must reach disk
                // too, not only live memory (see ApplyLiveSafetyOverlay).
                List<string> overlaid = SettingsMerge.ApplyLiveSafetyOverlay(
                    snapshotJson, LiveSettingsJson(snapshotJson), mergedJson);
                if (overlaid.Count > 0)
                {
                    mergedSettings = mergedJson.ToObject<OmnixSettings>() ??
                        mergedSettings;
                    MigrateSettingsIfNeeded(mergedSettings);
                    mergedJson = SettingsJson(mergedSettings);
                }
                if (overlaid.Count > 0 || queuedKeyDeletions > 0)
                    RuntimeDiagnosticJournal.Settings(
                        "settings_queue_overlay", "applied", null,
                        "fields=" + string.Join(",", overlaid.ToArray()) +
                        ";keyDeletions=" + queuedKeyDeletions);
            }

            // Queued save: live state may have moved on since the snapshot
            // (a newer unsaved edit). Disk gets the merged snapshot, but the
            // live object keeps post-snapshot edits: three-way merge with
            // base=snapshot, current=live, remote=disk result. Those edits
            // remain a diff against the new base for the next save.
            OmnixSettings effectiveSettings = mergedSettings;
            Dictionary<string, string> effectiveKeys = mergedKeys;
            if (snapshotJson != null)
            {
                JObject effectiveJson = SettingsMerge.MergeSettings(
                    snapshotJson, LiveSettingsJson(snapshotJson), mergedJson);
                effectiveSettings = effectiveJson.ToObject<OmnixSettings>() ??
                    mergedSettings;
                MigrateSettingsIfNeeded(effectiveSettings);
                effectiveKeys = SettingsMerge.MergeKeys(
                    snapshotKeys, _plainKeys, mergedKeys);
            }
            List<string> changed = ApplyState(effectiveSettings, effectiveKeys, preserved);

            string writtenStamp;
            if (!TryWriteFile(mergedSettings, mergedKeys, preserved, out writtenStamp))
            {
                _lastSaveRetryable = true;
                // Adopt the remote state as the new merge base: local diffs
                // remain diffs and a retry save re-applies them.
                _baseSettings = remoteJson;
                _baseKeys = CopyKeys(remoteKeys);
                if (!remote.Missing && !remote.Corrupt)
                {
                    _lastStamp = remote.Stamp;
                    _fileExistedAtBase = true;
                }
                return ChangedArgs(changed, SettingsChangeSource.LocalSave);
            }

            _baseSettings = mergedJson;
            _baseKeys = CopyKeys(mergedKeys);
            _basePreserved = CopyKeys(preserved);
            _clearedPreserved.Clear();
            _deletedPreserved.Clear();
            _lastStamp = writtenStamp;
            _fileExistedAtBase = true;
            _corruptStampAtLoad = null;
            _diskCorrupt = false;
            _missingReloads = 0;
            UpdateStatCache();
            _lastSaveSucceeded = true;
            // Any successful write serializes only the DTO shape, so
            // legacy plaintext fields are gone from disk now.
            _plaintextPurgePending = false;
            _lastRefusalLogged = null;
            _explicitKeyDeletions.Clear();
            return ChangedArgs(changed, SettingsChangeSource.LocalSave);
        }

        private Dictionary<string, string> ComputePreserved(
            Dictionary<string, string> remotePreserved,
            Dictionary<string, string> mergedKeys,
            Dictionary<string, string> currentKeys = null,
            bool remoteAuthoritative = false)
        {
            if (currentKeys == null) currentKeys = _plainKeys;
            var preserved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Start from what is on disk now. When the disk file parsed
            // cleanly it is authoritative: a preserved entry another
            // host deleted must not resurrect from this process's stale
            // copy. Only for corrupt/missing recovery do we add our own
            // preserved entries the disk does not know. Drop any
            // provider this process explicitly set or deleted since
            // base, and any now present as plaintext.
            foreach (var kv in remotePreserved) preserved[kv.Key] = kv.Value;
            if (!remoteAuthoritative)
                foreach (var kv in _preservedProtected)
                    if (!preserved.ContainsKey(kv.Key)) preserved[kv.Key] = kv.Value;

            var drop = new List<string>();
            foreach (string provider in preserved.Keys)
            {
                string baseKey, currentKey;
                bool hadBase = _baseKeys.TryGetValue(provider, out baseKey);
                bool hasCurrent = currentKeys.TryGetValue(provider, out currentKey);
                bool locallyTouched = hadBase != hasCurrent ||
                    (hadBase && hasCurrent && baseKey != currentKey) ||
                    (!hadBase && hasCurrent);
                if (locallyTouched || mergedKeys.ContainsKey(provider) ||
                    _deletedPreserved.Contains(provider) ||
                    _explicitKeyDeletions.Contains(provider) ||
                    _clearedPreserved.Contains(provider)) drop.Add(provider);
            }
            foreach (string provider in drop) preserved.Remove(provider);
            EnforcePreservedBudget(preserved);
            return preserved;
        }

        private bool TryWriteFile(OmnixSettings settings,
            Dictionary<string, string> plainKeys,
            Dictionary<string, string> preserved, out string stamp)
        {
            stamp = null;
            string tmp = null;
            var sensitiveBuffers = new List<byte[]>();
            try
            {
                var dto = new SettingsDto { Settings = settings };
                dto.ProtectedKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in plainKeys)
                {
                    byte[] plain = Encoding.UTF8.GetBytes(kv.Value ?? "");
                    byte[] prot = null;
                    sensitiveBuffers.Add(plain);
                    try
                    {
                        prot = _protector.Protect(plain);
                        // Version marker: future values are unambiguous
                        // ciphertext, never raw-key lookalikes.
                        dto.ProtectedKeys[kv.Key] =
                            "dpapi1:" + Convert.ToBase64String(prot);
                    }
                    finally
                    {
                        if (prot != null) Array.Clear(prot, 0, prot.Length);
                    }
                }
                foreach (var kv in preserved)
                    if (!dto.ProtectedKeys.ContainsKey(kv.Key))
                        dto.ProtectedKeys[kv.Key] = kv.Value;

                string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
                // Never write a file our own loader would reject as
                // oversized/corrupt: failing this save keeps the last
                // good settings.dat (and its keys) intact.
                if (Magic.Length + Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
                {
                    Logger.Error("settings",
                        "Save refused: serialized settings exceed the " +
                        MaxFileBytes + "-byte safety limit.", null);
                    return false;
                }
                string directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                byte[] fileBytes = Concat(Magic, Encoding.UTF8.GetBytes(json));
                try
                {
                    stamp = StampOf(fileBytes);
                    using (var stream = new FileStream(tmp, FileMode.Create,
                        FileAccess.Write, FileShare.None))
                    {
                        stream.Write(fileBytes, 0, fileBytes.Length);
                        stream.Flush(true);
                    }
                }
                finally { Array.Clear(fileBytes, 0, fileBytes.Length); }

                // Atomic same-volume replacement; brief retries absorb
                // antivirus/indexer sharing violations. The cross-process
                // mutex already excludes other OMNIX hosts.
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(_path)) File.Replace(tmp, _path, null);
                        else File.Move(tmp, _path);
                        break;
                    }
                    catch (IOException) when (attempt < 5)
                    {
                        Thread.Sleep(50 * (attempt + 1));
                    }
                    catch (UnauthorizedAccessException) when (attempt < 5)
                    {
                        Thread.Sleep(50 * (attempt + 1));
                    }
                }
                tmp = null;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("settings", "Failed to save settings.", ex);
                stamp = null;
                return false;
            }
            finally
            {
                foreach (var buffer in sensitiveBuffers)
                    if (buffer != null) Array.Clear(buffer, 0, buffer.Length);
                if (!string.IsNullOrEmpty(tmp))
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }

        // ---------------------------------------------------------- reload

        /// <summary>Re-read settings.dat if another host changed it. Returns
        /// true when a remote change was applied to in-memory state. Safe to
        /// call any time (watcher, poll, before showing/saving settings).</summary>
        public bool ReloadIfChanged()
        {
            SettingsChangedEventArgs pending = null;
            bool applied = false;
            bool purgePlaintext = false;
            lock (_gate)
            {
                if (_disposed) return false;
                using (var mutex = AcquireCrossProcessMutex(1000))
                {
                    if (mutex == null)
                    {
                        ScheduleReload(500);
                        return false;
                    }
                    applied = ReloadLocked(out pending, out purgePlaintext);
                }
                if (pending != null) _pendingEvents.Enqueue(pending);
            }
            DrainSettingsEvents();
            // A legacy plaintext key found on disk must not linger: re-save
            // (merge-protected) to purge it into DPAPI storage.
            if (purgePlaintext) SaveExplicit();
            return applied;
        }

        /// <summary>Caller holds _gate and the cross-process mutex.</summary>
        private bool ReloadLocked(out SettingsChangedEventArgs pending, out bool purgePlaintext)
        {
            pending = null;
            purgePlaintext = false;
            ParsedFile remote = ReadDisk();

            if (remote.Missing)
            {
                UpdateStatCache();
                if (!_fileExistedAtBase) return false;
                // Debounce deletion: a non-atomic external replace is
                // delete+create; only honour a deletion that persists.
                if (++_missingReloads < 2)
                {
                    ScheduleReload(1000);
                    return false;
                }
                _missingReloads = 0;
                JObject baseline = SettingsJson(CorruptDefaults());
                var emptyKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                JObject mergedJson = SettingsMerge.MergeSettings(
                    _baseSettings, SettingsJson(Settings), baseline);
                Dictionary<string, string> mergedKeys =
                    SettingsMerge.MergeKeys(_baseKeys, _plainKeys, emptyKeys);
                OmnixSettings merged = mergedJson.ToObject<OmnixSettings>() ?? CorruptDefaults();
                MigrateSettingsIfNeeded(merged);
                List<string> changed = ApplyState(merged, mergedKeys,
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                RebasePendingSnapshot(baseline, emptyKeys);
                _baseSettings = baseline;
                _baseKeys = emptyKeys;
                _baseVersion++;
                _lastStamp = null;
                _fileExistedAtBase = false;
                Logger.Startup("settings.dat deleted externally — reset to fail-safe defaults " +
                    "(unsaved local edits kept).");
                pending = ChangedArgs(changed, SettingsChangeSource.RemoteReload);
                return changed.Count > 0;
            }
            _missingReloads = 0;

            if (remote.Corrupt)
            {
                // Keep last good state; never fail open and never overwrite.
                _diskCorrupt = true;
                UpdateStatCache();
                if (remote.Stamp != _lastCorruptStampLogged)
                {
                    _lastCorruptStampLogged = remote.Stamp;
                    Logger.Error("settings", "settings.dat changed externally but is corrupt (" +
                        remote.CorruptReason + "); keeping last good in-memory settings.", null);
                }
                return false;
            }

            _diskCorrupt = false;
            if (remote.Stamp != null && remote.Stamp == _lastStamp)
            {
                UpdateStatCache();
                // A failed plaintext purge leaves the same stamp:
                // retry it on reload until the file is clean.
                purgePlaintext = _plaintextPurgePending &&
                    remote.FoundPlaintextKeys;
                return purgePlaintext;
            }

            JObject remoteJson = SettingsJson(remote.Settings);
            JObject mergedSettingsJson = SettingsMerge.MergeSettings(
                _baseSettings, SettingsJson(Settings), remoteJson);
            Dictionary<string, string> mergedKeySet =
                SettingsMerge.MergeKeys(_baseKeys, _plainKeys, remote.PlainKeys);
            Dictionary<string, string> preserved =
                ComputePreserved(remote.PreservedProtected, mergedKeySet);

            OmnixSettings mergedSettings = mergedSettingsJson.ToObject<OmnixSettings>() ??
                CorruptDefaults();
            MigrateSettingsIfNeeded(mergedSettings);
            List<string> changedFields = ApplyState(mergedSettings, mergedKeySet, preserved);

            RebasePendingSnapshot(remoteJson, remote.PlainKeys);
            _baseSettings = remoteJson;
            _baseKeys = CopyKeys(remote.PlainKeys);
            _baseVersion++;
            _basePreserved = CopyKeys(remote.PreservedProtected);
            _clearedPreserved.RemoveWhere(
                id => !remote.PreservedProtected.ContainsKey(id));
            _lastStamp = remote.Stamp;
            _fileExistedAtBase = true;
            UpdateStatCache();
            purgePlaintext = remote.FoundPlaintextKeys &&
                !remote.FutureSchema;
            pending = ChangedArgs(changedFields, SettingsChangeSource.RemoteReload);
            if (changedFields.Count > 0)
                Logger.Startup("settings reloaded from another host: " +
                    string.Join(",", changedFields.ToArray()));
            return changedFields.Count > 0;
        }

        // --------------------------------------------------------- watcher

        private void StartWatching()
        {
            try
            {
                string directory = Path.GetDirectoryName(_path);
                if (string.IsNullOrEmpty(directory)) return;
                Directory.CreateDirectory(directory);
                UpdateStatCache();

                _debounceTimer = new Timer(delegate { SafeReload(); }, null,
                    Timeout.Infinite, Timeout.Infinite);
                // Poll fallback: FileSystemWatcher can miss events (buffer
                // overflow, some filesystems). A stat every 5s is negligible
                // inside Office and bounds staleness even then.
                _pollTimer = new Timer(delegate { PollTick(); }, null, 5000, 5000);
                StartWatcher(directory);
            }
            catch (Exception ex)
            {
                Logger.Error("settings", "Settings watcher could not start; " +
                    "cross-host changes will apply on next save/restart.", ex);
            }
        }

        private void StartWatcher(string directory)
        {
            try
            {
                if (_watcher != null)
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Dispose();
                }
                _watcher = new FileSystemWatcher(directory, Path.GetFileName(_path));
                _watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName |
                    NotifyFilters.Size;
                _watcher.Changed += OnFileEvent;
                _watcher.Created += OnFileEvent;
                _watcher.Renamed += OnFileEvent;
                _watcher.Deleted += OnFileEvent;
                _watcher.Error += delegate
                {
                    Logger.Error("settings", "Settings watcher error; restarting watcher.", null);
                    try { StartWatcher(directory); } catch { }
                    ScheduleReload(300);
                };
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                Logger.Error("settings", "Settings watcher failed to start.", ex);
            }
        }

        private void OnFileEvent(object sender, FileSystemEventArgs e)
        {
            ScheduleReload(300);
        }

        private void ScheduleReload(int delayMs)
        {
            if (_disposed || _debounceTimer == null) return;
            try { _debounceTimer.Change(delayMs, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        private void SafeReload()
        {
            try { ReloadIfChanged(); }
            catch (Exception ex) { Logger.Error("settings", "Settings reload failed.", ex); }
        }

        private void PollTick()
        {
            if (_disposed) return;
            try
            {
                long length = -1, ticks = 0;
                var info = new FileInfo(_path);
                if (info.Exists)
                {
                    length = info.Length;
                    ticks = info.LastWriteTimeUtc.Ticks;
                }
                if (length != _lastStatLength || ticks != _lastStatTicks)
                    ScheduleReload(50);
            }
            catch { /* stat failure: next poll retries */ }
        }

        private void UpdateStatCache()
        {
            try
            {
                var info = new FileInfo(_path);
                if (info.Exists)
                {
                    _lastStatLength = info.Length;
                    _lastStatTicks = info.LastWriteTimeUtc.Ticks;
                }
                else
                {
                    _lastStatLength = -1;
                    _lastStatTicks = 0;
                }
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            try { FlushPendingSave(); } catch { }
            _disposed = true;
            try { if (_queueTimer != null) _queueTimer.Dispose(); } catch { }
            try { if (_watcher != null) _watcher.Dispose(); } catch { }
            try { if (_debounceTimer != null) _debounceTimer.Dispose(); } catch { }
            try { if (_pollTimer != null) _pollTimer.Dispose(); } catch { }
        }

        // ------------------------------------------------------------ keys

        public string GetApiKey(string providerId)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return null;
            lock (_gate)
            {
                // SetApiKey trims the id; a padded lookup id missed
                // the stored key and read as "no key configured".
                string value;
                return _plainKeys.TryGetValue(providerId.Trim(), out value) ? value : null;
            }
        }

        public void SetApiKey(string providerId, string plainKey)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            string id = providerId.Trim();
            // Load drops ids over 64 chars; storing one would silently
            // lose the key on the next restart.
            if (id.Length > 64) return;
            // Trim paste whitespace before DPAPI storage so the stored
            // secret is exactly the key (send-time validation still
            // rejects internal CR/LF/spaces).
            string key = string.IsNullOrWhiteSpace(plainKey) ? null : plainKey.Trim();
            if (key != null && (key.Length > MaxApiKeyChars ||
                ContainsControlChar(key) || !IsSendableKey(key)))
            {
                // Reject, never truncate: a truncated key fails auth
                // mysteriously, and an oversized/control-char paste
                // (whole config file, header injection shape) must not
                // reach DPAPI storage. Same for a key send-time
                // validation can never send ("Bearer sk-..." paste,
                // internal space, non-ASCII): storing it reported
                // success, then every send failed invalid format.
                // Previous key stays untouched.
                _lastSaveSucceeded = false;
                Logger.Error("settings",
                    "API key rejected: exceeds " + MaxApiKeyChars +
                    " characters or contains characters a provider " +
                    "header cannot carry (spaces or non-ASCII).", null);
                return;
            }
            string priorPlain;
            string priorPreserved;
            bool priorDeleted;
            bool priorExplicit;
            bool priorCleared;
            lock (_gate)
            {
                _plainKeys.TryGetValue(id, out priorPlain);
                _preservedProtected.TryGetValue(id, out priorPreserved);
                priorDeleted = _deletedPreserved.Contains(id);
                priorExplicit = _explicitKeyDeletions.Contains(id);
                priorCleared = _clearedPreserved.Contains(id);
                string replacedKey = priorPlain != key ? priorPlain : null;
                if (key == null)
                {
                    _plainKeys.Remove(id);
                    _preservedProtected.Remove(id);
                    _deletedPreserved.Add(id);
                    _explicitKeyDeletions.Add(id);
                    _clearedPreserved.Add(id);
                }
                else
                {
                    _plainKeys[id] = key;
                    _deletedPreserved.Remove(id);
                    _explicitKeyDeletions.Remove(id);
                    _clearedPreserved.Remove(id);
                    LogRedactor.RegisterKnownSecret(key);
                }
                // Rotated/removed key leaves the known-secret
                // registry unless another provider still uses it
                // (net1037): dead keys must not evict live ones.
                if (replacedKey != null &&
                    !_plainKeys.ContainsValue(replacedKey))
                    LogRedactor.UnregisterKnownSecret(replacedKey);
            }
            // Entering/clearing a key is an explicit credential
            // save: it is the recovery path for a corrupt file.
            SaveExplicit();
            if (!_lastSaveSucceeded)
            {
                // Roll back the live key state: a failed save must not
                // leave the new (or deleted) key in force for sends
                // while disk still holds the old one -- the user was
                // told the save failed. Only this id, and only if no
                // newer change superseded ours during the save.
                lock (_gate)
                {
                    string current;
                    _plainKeys.TryGetValue(id, out current);
                    if (current == key)
                    {
                        if (priorPlain == null) _plainKeys.Remove(id);
                        else _plainKeys[id] = priorPlain;
                        if (priorPreserved == null)
                            _preservedProtected.Remove(id);
                        else _preservedProtected[id] = priorPreserved;
                        if (priorDeleted) _deletedPreserved.Add(id);
                        else _deletedPreserved.Remove(id);
                        if (priorExplicit) _explicitKeyDeletions.Add(id);
                        else _explicitKeyDeletions.Remove(id);
                        if (priorCleared) _clearedPreserved.Add(id);
                        else _clearedPreserved.Remove(id);
                    }
                }
            }
        }

        // Mirrors ProviderProtocol.TryCleanApiKey (send path):
        // visible ASCII only, no spaces.
        private static bool IsSendableKey(string value)
        {
            foreach (char c in value)
                if (c <= ' ' || c >= 0x7f) return false;
            return true;
        }

        private static bool ContainsControlChar(string value)
        {
            foreach (char c in value)
                if (char.IsControl(c)) return true;
            return false;
        }

        public static bool IsApiKeyAcceptable(string key)
        {
            if (string.IsNullOrEmpty(key)) return true;
            return key.Length <= MaxApiKeyChars &&
                   !ContainsControlChar(key) && IsSendableApiKey(key);
        }

        // Mirrors send-time TryCleanApiKey: a pasted "Bearer sk-...",
        // internal space, or non-ASCII/zero-width character saved
        // "successfully" before, then every Detect/chat failed with
        // invalid format. Reject at save, previous key untouched.
        private static bool IsSendableApiKey(string value)
        {
            foreach (char c in value)
                if (c <= ' ' || c >= 0x7f) return false;
            return true;
        }

        public bool HasApiKey(string providerId)
        {
            return !string.IsNullOrEmpty(GetApiKey(providerId));
        }

        /// <summary>True when undecryptable ciphertext for this
        /// provider is preserved (displays as an empty key box).
        /// Settings needs this to offer the clear path: without it
        /// a dirty empty box compared equal to the loaded empty
        /// value and the preserved entry could never be deleted
        /// from the UI.</summary>
        public bool HasPreservedKey(string providerId)
        {
            return HasPreservedProtectedKey(providerId);
        }

        public bool HasPreservedProtectedKey(string providerId)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return false;
            lock (_gate)
                return _preservedProtected.ContainsKey(providerId.Trim());
        }

        // Crash/AV-lock orphans of the atomic write carry protected
        // keys (and, in old files, possibly raw plaintext): sweep
        // stale ones at startup. Age guard protects a concurrent
        // host's in-flight save.
        private void SweepStaleTmpFiles()
        {
            try
            {
                string directory = Path.GetDirectoryName(_path);
                if (string.IsNullOrEmpty(directory) ||
                    !Directory.Exists(directory)) return;
                string prefix = Path.GetFileName(_path) + ".";
                foreach (string file in Directory.GetFiles(directory,
                             prefix + "*.tmp"))
                {
                    try
                    {
                        // Only this build's own tmp shape
                        // (settings.dat.<32-hex>.tmp): a user/support
                        // copy named settings.dat.backup.tmp was
                        // silently deleted at startup.
                        string name = Path.GetFileName(file);
                        string middle = name.Substring(prefix.Length,
                            name.Length - prefix.Length - ".tmp".Length);
                        bool ownShape = middle.Length == 32;
                        if (ownShape)
                            foreach (char c in middle)
                                if (!Uri.IsHexDigit(c)) ownShape = false;
                        if (ownShape &&
                            File.GetLastWriteTimeUtc(file) <
                            DateTime.UtcNow.AddHours(-1))
                            File.Delete(file);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // ---------------------------------------------------------- helpers

        private sealed class MutexLease : IDisposable
        {
            private Mutex _mutex;
            public MutexLease(Mutex mutex) { _mutex = mutex; }
            public void Dispose()
            {
                if (_mutex == null) return;
                try { _mutex.ReleaseMutex(); } catch { }
                try { _mutex.Dispose(); } catch { }
                _mutex = null;
            }
        }

        /// <summary>Named mutex serializing settings.dat access across the
        /// Excel/Word/PowerPoint processes (same user session). Returns null
        /// on timeout: callers must not write without it.</summary>
        private MutexLease AcquireCrossProcessMutex(int timeoutMs)
        {
            Mutex mutex = null;
            try
            {
                string name = "Local\\OMNIX.Settings." +
                    StampOf(Encoding.UTF8.GetBytes(_path.ToLowerInvariant())).Substring(0, 16);
                mutex = new Mutex(false, name);
                bool acquired;
                try { acquired = mutex.WaitOne(timeoutMs); }
                catch (AbandonedMutexException) { acquired = true; } // previous holder died
                if (!acquired)
                {
                    mutex.Dispose();
                    return null;
                }
                return new MutexLease(mutex);
            }
            catch (Exception ex)
            {
                Logger.Error("settings", "Cross-process settings lock unavailable.", ex);
                if (mutex != null) { try { mutex.Dispose(); } catch { } }
                return null;
            }
        }

        private static readonly PropertyInfo[] SettingsProperties =
            typeof(OmnixSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance);

        /// <summary>Apply merged state into the live Settings object in place
        /// (identity preserved, so references already held by views/gateway
        /// see new values) and return changed top-level field names.</summary>
        private List<string> ApplyState(OmnixSettings merged,
            Dictionary<string, string> mergedKeys,
            Dictionary<string, string> preserved)
        {
            List<string> changed = SettingsMerge.DiffFields(
                SettingsJson(Settings), SettingsJson(merged));
            if (!SettingsMerge.KeysEqual(_plainKeys, mergedKeys) &&
                !changed.Contains("ApiKeys"))
                changed.Add("ApiKeys");

            foreach (PropertyInfo prop in SettingsProperties)
            {
                if (!prop.CanRead || !prop.CanWrite) continue;
                prop.SetValue(Settings, prop.GetValue(merged, null), null);
            }
            ReplaceKeys(mergedKeys, preserved);
            return changed;
        }

        private void ReplaceKeys(Dictionary<string, string> plain,
            Dictionary<string, string> preserved)
        {
            // Keys dropped by a reload/merge leave the known-secret
            // registry (net1037), unless still present in the new set.
            var dropped = new List<string>();
            foreach (string old in _plainKeys.Values)
                if (!plain.ContainsValue(old) &&
                    !dropped.Contains(old))
                    dropped.Add(old);
            _plainKeys.Clear();
            foreach (string old in dropped)
                LogRedactor.UnregisterKnownSecret(old);
            foreach (var kv in plain)
            {
                _plainKeys[kv.Key] = kv.Value;
                // Known-secret redaction: a bare stored key pasted into
                // chat/logs must never reach disk or the bug export.
                LogRedactor.RegisterKnownSecret(kv.Value);
            }
            _preservedProtected =
                new Dictionary<string, string>(preserved, StringComparer.OrdinalIgnoreCase);
        }

        private static Dictionary<string, string> CopyKeys(IDictionary<string, string> keys)
        {
            return new Dictionary<string, string>(keys, StringComparer.OrdinalIgnoreCase);
        }

        private static JObject SettingsJson(OmnixSettings settings)
        {
            return JObject.FromObject(settings);
        }

        // Queued-save flush runs on a timer thread while views
        // mutate the live Settings dictionaries without _gate:
        // JObject.FromObject could throw "collection modified" on
        // the Timer callback (process-level in .NET Framework) or
        // serialize torn state. Retry briefly, then fall back to
        // the queued snapshot (disk still gets the toggle; live
        // post-snapshot edits remain a diff for the next save).
        private JObject LiveSettingsJson(JObject fallback)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { return SettingsJson(Settings); }
                catch (InvalidOperationException)
                {
                    if (attempt < 2) Thread.Sleep(2);
                }
                catch (JsonSerializationException)
                {
                    if (attempt < 2) Thread.Sleep(2);
                }
            }
            return fallback != null
                ? (JObject)fallback.DeepClone()
                : SettingsJson(CorruptDefaults());
        }

        private static SettingsChangedEventArgs ChangedArgs(List<string> changed,
            SettingsChangeSource source)
        {
            if (changed == null || changed.Count == 0) return null;
            return new SettingsChangedEventArgs(changed.ToArray(), source);
        }

        // Single drainer for _pendingEvents: handlers run outside
        // _gate, in state-change order. A handler that saves or
        // reloads reentrantly enqueues and returns here (the outer
        // drain picks its event up next) — no deadlock, no reorder.
        private void DrainSettingsEvents()
        {
            lock (_gate)
            {
                if (_raisingEvents || _pendingEvents.Count == 0) return;
                _raisingEvents = true;
            }
            try
            {
                while (true)
                {
                    SettingsChangedEventArgs args;
                    lock (_gate)
                    {
                        if (_pendingEvents.Count == 0) return;
                        args = _pendingEvents.Dequeue();
                    }
                    EventHandler<SettingsChangedEventArgs> handlers =
                        SettingsChanged;
                    if (handlers == null) continue;
                    foreach (EventHandler<SettingsChangedEventArgs> handler
                        in handlers.GetInvocationList())
                    {
                        try { handler(this, args); }
                        catch (Exception ex)
                        {
                            Logger.Error("settings",
                                "SettingsChanged handler failed.", ex);
                        }
                    }
                }
            }
            finally
            {
                lock (_gate) { _raisingEvents = false; }
                // An event enqueued between the empty check and the
                // flag reset must not wait for the next save.
                bool more;
                lock (_gate) { more = _pendingEvents.Count > 0; }
                if (more) DrainSettingsEvents();
            }
        }

        private static string StampOf(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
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

        // -------------------------------------------------------- migration
        // (unchanged semantics; parameterized so a remote file parsed during
        // reload/save-merge is migrated exactly like the initial load)

        private static bool MigrateSettingsIfNeeded(OmnixSettings settings)
        {
            bool changed = false;
            if (settings == null) return false;

            if (settings.SchemaVersion < 6 &&
                settings.MigrateLegacySpeedPreset())
                changed = true;

            if (settings.Models == null)
            {
                settings.Models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                changed = true;
            }
            // JSON dictionaries are case-sensitive: migration below
            // reads Models/SavedModels by canonical provider id, so
            // a schema-5 {"Gemini":"gemini-3.8-flash"} defeated the
            // schema-6 seeded-default clear (and {"GEMINI":[...]}
            // hid a user pick). Re-key case-insensitively first.
            if (!object.Equals(settings.Models.Comparer,
                    StringComparer.OrdinalIgnoreCase))
            {
                var rekeyed = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var kv in settings.Models)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    string key = kv.Key.Trim();
                    string existing;
                    if (!rekeyed.TryGetValue(key, out existing) ||
                        (string.IsNullOrWhiteSpace(existing) &&
                         !string.IsNullOrWhiteSpace(kv.Value)))
                        rekeyed[key] = kv.Value;
                }
                settings.Models = rekeyed;
                changed = true;
            }
            if (settings.SavedModels != null &&
                !object.Equals(settings.SavedModels.Comparer,
                    StringComparer.OrdinalIgnoreCase))
            {
                var rekeyedSaved =
                    new Dictionary<string, List<string>>(
                        StringComparer.OrdinalIgnoreCase);
                foreach (var kv in settings.SavedModels)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    string key = kv.Key.Trim();
                    List<string> existing;
                    if (rekeyedSaved.TryGetValue(key, out existing))
                    {
                        if (kv.Value != null)
                            foreach (string entry in kv.Value)
                                if (!existing.Contains(entry))
                                    existing.Add(entry);
                    }
                    else
                        rekeyedSaved[key] = kv.Value != null
                            ? new List<string>(kv.Value)
                            : new List<string>();
                }
                settings.SavedModels = rekeyedSaved;
                changed = true;
            }

            if (settings.SchemaVersion < 2)
            {
                string model;
                if (!settings.Models.TryGetValue("gemini", out model) || string.IsNullOrWhiteSpace(model) ||
                    string.Equals(model, "gemini-2.0-flash", StringComparison.OrdinalIgnoreCase))
                    settings.Models["gemini"] = "gemini-3.6-flash";
                if (!settings.Models.TryGetValue("groq", out model) || string.IsNullOrWhiteSpace(model) ||
                    string.Equals(model, "llama-3.3-70b-versatile", StringComparison.OrdinalIgnoreCase))
                    settings.Models["groq"] = "openai/gpt-oss-120b";
                if (!settings.Models.ContainsKey("openrouter") || string.IsNullOrWhiteSpace(settings.Models["openrouter"]))
                    settings.Models["openrouter"] = "openrouter/auto";
                EnsureCommonDefaults(settings);
                settings.SchemaVersion = 2;
                changed = true;
            }

            if (settings.SchemaVersion < 3)
            {
                string model;
                if (!settings.Models.TryGetValue("gemini", out model) || string.IsNullOrWhiteSpace(model) ||
                    string.Equals(model, "gemini-3.6-flash", StringComparison.OrdinalIgnoreCase))
                    settings.Models["gemini"] = "gemini-3.8-flash";
                if (!settings.Models.TryGetValue("openrouter", out model) || string.IsNullOrWhiteSpace(model) ||
                    string.Equals(model, "openrouter/auto", StringComparison.OrdinalIgnoreCase))
                    settings.Models["openrouter"] = "openrouter/free";
                if (!settings.Models.ContainsKey("mistral"))
                    settings.Models["mistral"] = "mistral-small-latest";
                if (!settings.Models.ContainsKey("cerebras"))
                    settings.Models["cerebras"] = "gpt-oss-120b";
                EnsureCommonDefaults(settings);
                settings.SchemaVersion = 3;
                changed = true;
            }

            if (settings.SchemaVersion < 4)
            {
                if (!settings.Models.ContainsKey("huggingface") ||
                    string.IsNullOrWhiteSpace(settings.Models["huggingface"]))
                    settings.Models["huggingface"] = "openai/gpt-oss-120b:fastest";
                EnsureCommonDefaults(settings);
                settings.SchemaVersion = 4;
                changed = true;
            }

            if (settings.SchemaVersion < 5)
            {
                // Old default was System (light on light Windows);
                // new default is Dark/black. Explicit Light is a
                // user choice and is preserved; choices saved at
                // schema 5 are never overridden again.
                if (settings.Theme == ThemeMode.System)
                    settings.Theme = ThemeMode.Dark;
                settings.SchemaVersion = 5;
                changed = true;
            }

            if (settings.SchemaVersion < 6)
            {
                // No preselected/default model for any provider (incl.
                // NVIDIA Nemotron): clear every model value an earlier
                // schema seeded as a default, so Settings shows only
                // "Custom model" until the user selects a detected
                // model. A value the user actually picked from the
                // detected list is in SavedModels and is preserved;
                // any non-seeded (typed/detected) value is untouched.
                foreach (var seeded in SeededDefaultModels)
                {
                    string current;
                    if (!settings.Models.TryGetValue(seeded.Key, out current) ||
                        string.IsNullOrWhiteSpace(current))
                        continue;
                    bool isSeeded = false;
                    foreach (string value in seeded.Value)
                        if (string.Equals(current.Trim(), value,
                                StringComparison.OrdinalIgnoreCase))
                            isSeeded = true;
                    if (!isSeeded) continue;
                    List<string> saved;
                    if (settings.SavedModels != null &&
                        settings.SavedModels.TryGetValue(seeded.Key, out saved) &&
                        saved != null && (saved.Contains(current) || saved.Contains(current.Trim())))
                        continue;
                    settings.Models[seeded.Key] = "";
                }
                if (settings.CustomProvider != null &&
                    string.Equals((settings.CustomProvider.Model ?? "").Trim(),
                        "gpt-4o-mini", StringComparison.OrdinalIgnoreCase))
                {
                    List<string> savedCustom;
                    bool userPicked = settings.SavedModels != null &&
                        settings.SavedModels.TryGetValue("custom", out savedCustom) &&
                        savedCustom != null &&
                        savedCustom.Contains(settings.CustomProvider.Model);
                    if (!userPicked) settings.CustomProvider.Model = "";
                }
                settings.SchemaVersion = 6;
                changed = true;
            }

            if (OmnixSettings.ConsumeLegacyConfirmEveryWrite(settings))
                changed = true;

            if (settings.SavedModels == null)
            {
                settings.SavedModels = new Dictionary<string, List<string>>();
                // 0 is Instant, a real user choice; never rewrite it.
                if (string.IsNullOrWhiteSpace(settings.BusinessLocale))
                    settings.BusinessLocale = "Afghanistan; Dari; currency AFN";
                changed = true;
            }
            if (settings.CustomProvider == null)
            {
                settings.CustomProvider = new CustomProviderConfig
                {
                    Name = "My Endpoint",
                    BaseUrl = "http://localhost:8080/v1",
                    Model = ""
                };
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(settings.SelectedProviderId))
            { settings.SelectedProviderId = "kilo"; changed = true; }
            if (string.IsNullOrWhiteSpace(settings.PreferredLocalProviderId))
            { settings.PreferredLocalProviderId = "ollama"; changed = true; }
            if (string.IsNullOrWhiteSpace(settings.UiLanguage))
            { settings.UiLanguage = "en"; changed = true; }
            if (settings.ClampLimits()) changed = true;
            return changed;
        }

        // Model values earlier schemas seeded as per-provider defaults
        // (also the values the old Settings UI fallback could persist
        // on a provider switch). Schema 6 clears exactly these, unless
        // the user picked the same model from the detected list
        // (SavedModels). Never add a new default here: no provider
        // gets a preselected model.
        private static readonly Dictionary<string, string[]> SeededDefaultModels =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "gemini", new[] { "gemini-2.0-flash", "gemini-3.6-flash", "gemini-3.8-flash" } },
                { "groq", new[] { "llama-3.3-70b-versatile", "openai/gpt-oss-120b" } },
                { "openrouter", new[] { "openrouter/auto", "openrouter/free" } },
                { "mistral", new[] { "mistral-small-latest" } },
                { "huggingface", new[] { "openai/gpt-oss-120b:fastest" } },
                { "cerebras", new[] { "gpt-oss-120b" } },
                { "kilo", new[] { "kilo-auto/free" } },
                { "zai", new[] { "glm-4.7-flash" } },
                { "cohere", new[] { "command-a-plus-05-2026" } },
                { "qwen", new[] { "qwen3.8-flash" } },
                { "sambanova", new[] { "gpt-oss-120b" } },
                { "nvidia", new[] { "nvidia/nemotron-3.5-lightning-30b-a3b" } },
                { "siliconflow", new[] { "deepseek-ai/DeepSeek-V4-Flash" } },
                { "cloudflare", new[] { "@cf/openai/gpt-oss-120b" } },
                { "custom", new[] { "gpt-4o-mini" } },
            };

        private static void EnsureCommonDefaults(OmnixSettings settings)
        {
            // Keys exist for every provider, but no model is ever
            // preselected: empty until the user selects a detected
            // model or types a custom one.
            foreach (string providerId in new[]
            {
                "gemini", "groq", "openrouter", "mistral", "huggingface",
                "cerebras", "kilo", "zai", "cohere", "qwen", "sambanova",
                "nvidia", "siliconflow", "cloudflare", "ollama",
                "lmstudio", "custom"
            })
                if (!settings.Models.ContainsKey(providerId))
                    settings.Models[providerId] = "";

            if (string.IsNullOrWhiteSpace(settings.PreferredLocalProviderId)) settings.PreferredLocalProviderId = "ollama";
            if (string.IsNullOrWhiteSpace(settings.SelectedProviderId)) settings.SelectedProviderId = "kilo";
            if (string.IsNullOrWhiteSpace(settings.UiLanguage)) settings.UiLanguage = "en";

            if (settings.CustomProvider == null)
            {
                settings.CustomProvider = new CustomProviderConfig
                {
                    Name = "My Endpoint",
                    BaseUrl = "http://localhost:8080/v1",
                    Model = ""
                };
            }
            settings.ClampLimits();
        }
    }
}
