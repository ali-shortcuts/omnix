using System;
using System.Collections.Generic;
using System.IO;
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
        // Providers the user explicitly cleared in this process:
        // their preserved ciphertext must drop too (an undecryptable
        // key displays empty, so plain-key diff alone never touches it).
        private readonly HashSet<string> _explicitKeyDeletions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Merge base: the disk state this process last loaded or wrote.
        private JObject _baseSettings;
        private Dictionary<string, string> _baseKeys =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string _lastStamp;          // SHA-256 of last known-good file bytes
        private long _lastStatLength = -1;  // poll fallback stat cache
        private long _lastStatTicks;
        private bool _fileExistedAtBase;
        private bool _hasGoodState;
        private string _corruptStampAtLoad;
        private string _lastCorruptStampLogged;
        private int _missingReloads;
        private volatile bool _diskCorrupt;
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

        public OmnixSettings Settings { get; private set; }
        public string SettingsFilePath { get { return _path; } }
        public bool LastSaveSucceeded { get { return _lastSaveSucceeded; } }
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
            bool needsPurgeSave = LoadInitial();
            if (_watchEnabled) StartWatching();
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
                _hasGoodState = true;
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
                _hasGoodState = false;
                _corruptStampAtLoad = parsed.Stamp;
                _diskCorrupt = true;
                Logger.Startup("settings.dat corrupt (" + parsed.CorruptReason +
                    ") — fail-safe defaults; raw file not retained in a backup (may contain credentials) " +
                    "and not overwritten until an explicit save.");
                return false;
            }

            Settings = parsed.Settings;
            ReplaceKeys(parsed.PlainKeys, parsed.PreservedProtected);
            _baseSettings = SettingsJson(parsed.Settings);
            _baseKeys = CopyKeys(parsed.PlainKeys);
            _lastStamp = parsed.Stamp;
            _fileExistedAtBase = true;
            _hasGoodState = true;
            Logger.Startup("settings loaded: provider=" + Settings.SelectedProviderId +
                " privacy=" + Settings.Privacy);
            return parsed.FoundPlaintextKeys || parsed.Migrated;
        }

        private static OmnixSettings CorruptDefaults()
        {
            var s = OmnixSettings.CreateDefaults();
            s.Privacy = PrivacyMode.AskBeforeSending;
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
                    root = JObject.Load(reader);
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
                var dto = root.ToObject<SettingsDto>();
                if (dto == null || dto.Settings == null)
                {
                    parsed.Corrupt = true;
                    parsed.CorruptReason = "null payload";
                    return parsed;
                }

                parsed.Settings = dto.Settings;
                parsed.Migrated = MigrateSettingsIfNeeded(parsed.Settings);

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
                    string firstFailureProvider = null;
                    Exception firstUnprotectError = null;
                    int budget = MaxProtectedKeys;
                    foreach (var kv in dto.ProtectedKeys)
                    {
                        if (kv.Key == null || kv.Key.Length == 0 || kv.Key.Length > 64 ||
                            kv.Value == null)
                            continue;
                        if (--budget < 0 || kv.Value.Length > 16384)
                        {
                            // Over budget / oversized: preserve verbatim
                            // instead of deleting on the next save (bounded
                            // by MaxPreservedKeys; excess dropped+counted).
                            if (!PreserveProtected(parsed, kv.Key, kv.Value))
                                preservedDropped++;
                            continue;
                        }
                        byte[] prot;
                        try { prot = Convert.FromBase64String(kv.Value); }
                        catch (FormatException)
                        {
                            // Preserve verbatim like unprotect failures:
                            // dropping here permanently deletes the
                            // entry on the next save.
                            if (!PreserveProtected(parsed, kv.Key, kv.Value))
                                preservedDropped++;
                            invalidBase64++;
                            if (firstFailureProvider == null) firstFailureProvider = kv.Key;
                            continue;
                        }
                        try
                        {
                            byte[] plain = _protector.Unprotect(prot);
                            try { parsed.PlainKeys[kv.Key] = Encoding.UTF8.GetString(plain); }
                            finally { Array.Clear(plain, 0, plain.Length); }
                        }
                        catch (Exception ex)
                        {
                            // DPAPI transient (profile not loaded, credential
                            // store hiccup): keep the ciphertext so a later
                            // save cannot permanently delete the key.
                            if (!PreserveProtected(parsed, kv.Key, kv.Value))
                                preservedDropped++;
                            unprotectFailed++;
                            if (firstFailureProvider == null) firstFailureProvider = kv.Key;
                            if (firstUnprotectError == null) firstUnprotectError = ex;
                        }
                        finally { Array.Clear(prot, 0, prot.Length); }
                    }
                    if (invalidBase64 + unprotectFailed + preservedDropped > 0)
                        Logger.Error("settings",
                            "Stored API keys: " + unprotectFailed +
                            " could not be unprotected (ciphertext preserved, " +
                            "unavailable this session), " + invalidBase64 +
                             " invalid base64 (preserved), " + preservedDropped +
                            " preserved entries over cap (dropped); first " +
                            "affected provider '" + firstFailureProvider + "'.",
                            firstUnprotectError);
                }
                foreach (var kv in legacyKeys)
                    if (!parsed.PlainKeys.ContainsKey(kv.Key) &&
                        !parsed.PreservedProtected.ContainsKey(kv.Key))
                        parsed.PlainKeys[kv.Key] = kv.Value;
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

        /// <returns>False when the preserved cap dropped the entry
        /// (caller aggregates the count into one log line).</returns>
        private static bool PreserveProtected(ParsedFile parsed, string provider, string value)
        {
            if (value == null || value.Length > 65536) return false;
            if (!parsed.PreservedProtected.ContainsKey(provider) &&
                parsed.PreservedProtected.Count >= MaxPreservedKeys)
                return false;
            parsed.PreservedProtected[provider] = value;
            return true;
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
            lock (_gate)
            {
                if (_pendingJson == null) return;
                json = _pendingJson;
                keys = _pendingKeys;
                generation = _pendingGeneration;
                _pendingJson = null;
                _pendingKeys = null;
                if (_queueTimer != null)
                {
                    try { _queueTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                }
            }
            SaveCore(false, json, keys, generation);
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
        private void SaveCore(bool explicitUserSave, JObject snapshotJson,
            Dictionary<string, string> snapshotKeys, long generation)
        {
            SettingsChangedEventArgs pending = null;
            lock (_gate)
            {
                if (_disposed) return;
                if (generation >= 0)
                {
                    if (generation != _saveGeneration) return; // superseded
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
                using (var mutex = AcquireCrossProcessMutex(3000))
                {
                    if (mutex == null)
                    {
                        Logger.Error("settings",
                            "Save skipped: another OMNIX host holds the settings lock.", null);
                        return;
                    }
                    pending = SaveLocked(explicitUserSave, snapshotJson, snapshotKeys);
                }
            }
            RaiseSettingsChanged(pending);
        }

        /// <summary>Caller holds _gate and the cross-process mutex.</summary>
        private SettingsChangedEventArgs SaveLocked(bool explicitUserSave,
            JObject snapshotJson, Dictionary<string, string> snapshotKeys)
        {
            ParsedFile remote = ReadDisk();
            JObject remoteJson;
            Dictionary<string, string> remoteKeys;
            Dictionary<string, string> remotePreserved;

            if (remote.Corrupt)
            {
                _diskCorrupt = true;
                bool mayOverwrite = explicitUserSave ||
                    (!_hasGoodState && remote.Stamp != null &&
                     remote.Stamp == _corruptStampAtLoad);
                if (!mayOverwrite)
                {
                    // Never destroy a file we cannot parse: it may hold the
                    // only copy of another host's keys/settings, and the
                    // corruption may be transient. Keep last good state.
                    Logger.Error("settings", "Save refused: settings.dat is corrupt (" +
                        remote.CorruptReason + "); keeping last good in-memory settings.", null);
                    return null;
                }
                // Corrupt at initial load and unchanged since: this explicit
                // save is the recovery path.
                remoteJson = _baseSettings;
                remoteKeys = _baseKeys;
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
                Logger.Error("settings", "Save refused: settings.dat schema " +
                    remote.Settings.SchemaVersion + " is newer than this build (" +
                    CurrentSchemaVersion + "); keeping it untouched.", null);
                return null;
            }

            JObject currentJson = snapshotJson ?? SettingsJson(Settings);
            Dictionary<string, string> currentKeys = snapshotKeys ?? _plainKeys;
            JObject mergedJson = SettingsMerge.MergeSettings(_baseSettings, currentJson, remoteJson);
            Dictionary<string, string> mergedKeys =
                SettingsMerge.MergeKeys(_baseKeys, currentKeys, remoteKeys);
            Dictionary<string, string> preserved =
                ComputePreserved(remotePreserved, mergedKeys, currentKeys,
                    !remote.Corrupt && !remote.Missing);

            OmnixSettings mergedSettings = mergedJson.ToObject<OmnixSettings>() ??
                CorruptDefaults();
            MigrateSettingsIfNeeded(mergedSettings);
            mergedJson = SettingsJson(mergedSettings);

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
                    snapshotJson, SettingsJson(Settings), mergedJson);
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
            _lastStamp = writtenStamp;
            _fileExistedAtBase = true;
            _hasGoodState = true;
            _corruptStampAtLoad = null;
            _diskCorrupt = false;
            _missingReloads = 0;
            UpdateStatCache();
            _lastSaveSucceeded = true;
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
                    _explicitKeyDeletions.Contains(provider)) drop.Add(provider);
            }
            foreach (string provider in drop) preserved.Remove(provider);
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
                foreach (var kv in preserved) dto.ProtectedKeys[kv.Key] = kv.Value;
                foreach (var kv in plainKeys)
                {
                    byte[] plain = Encoding.UTF8.GetBytes(kv.Value ?? "");
                    byte[] prot = null;
                    sensitiveBuffers.Add(plain);
                    try
                    {
                        prot = _protector.Protect(plain);
                        dto.ProtectedKeys[kv.Key] = Convert.ToBase64String(prot);
                    }
                    finally
                    {
                        if (prot != null) Array.Clear(prot, 0, prot.Length);
                    }
                }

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
            }
            RaiseSettingsChanged(pending);
            // A legacy plaintext key found on disk must not linger: re-save
            // (merge-protected) to purge it into DPAPI storage.
            if (purgePlaintext) Save();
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
                _baseSettings = baseline;
                _baseKeys = emptyKeys;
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
                return false; // our own write, or already applied
            }

            JObject remoteJson = SettingsJson(remote.Settings);
            JObject mergedSettingsJson = SettingsMerge.MergeSettings(
                _baseSettings, SettingsJson(Settings), remoteJson);
            Dictionary<string, string> mergedKeySet =
                SettingsMerge.MergeKeys(_baseKeys, _plainKeys, remote.PlainKeys);
            Dictionary<string, string> preserved =
                ComputePreserved(remote.PreservedProtected, mergedKeySet,
                    null, true);

            OmnixSettings mergedSettings = mergedSettingsJson.ToObject<OmnixSettings>() ??
                CorruptDefaults();
            MigrateSettingsIfNeeded(mergedSettings);
            List<string> changedFields = ApplyState(mergedSettings, mergedKeySet, preserved);

            _baseSettings = remoteJson;
            _baseKeys = CopyKeys(remote.PlainKeys);
            _lastStamp = remote.Stamp;
            _fileExistedAtBase = true;
            _hasGoodState = true;
            UpdateStatCache();
            purgePlaintext = remote.FoundPlaintextKeys;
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
            if (string.IsNullOrEmpty(providerId)) return null;
            lock (_gate)
            {
                string value;
                return _plainKeys.TryGetValue(providerId, out value) ? value : null;
            }
        }

        /// <summary>True when a typed key would be accepted (empty =
        /// clear is always acceptable). Settings UI checks this so a
        /// rejected paste is reported, not silently "saved".</summary>
        public static bool IsApiKeyAcceptable(string plainKey)
        {
            string key = string.IsNullOrWhiteSpace(plainKey)
                ? null : plainKey.Trim();
            return key == null || (key.Length <= MaxApiKeyChars &&
                !ContainsControlChar(key));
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
                ContainsControlChar(key)))
            {
                // Reject, never truncate: a truncated key fails auth
                // mysteriously, and an oversized/control-char paste
                // (whole config file, header injection shape) must not
                // reach DPAPI storage. Previous key stays untouched.
                _lastSaveSucceeded = false;
                Logger.Error("settings",
                    "API key rejected: exceeds " + MaxApiKeyChars +
                    " characters or contains control characters.", null);
                return;
            }
            lock (_gate)
            {
                if (key == null)
                {
                    _plainKeys.Remove(id);
                    _explicitKeyDeletions.Add(id);
                }
                else
                {
                    _plainKeys[id] = key;
                    _explicitKeyDeletions.Remove(id);
                    LogRedactor.RegisterKnownSecret(key);
                }
            }
            Save();
        }

        private static bool ContainsControlChar(string value)
        {
            foreach (char c in value)
                if (char.IsControl(c)) return true;
            return false;
        }

        public bool HasApiKey(string providerId)
        {
            return !string.IsNullOrEmpty(GetApiKey(providerId));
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
            _plainKeys.Clear();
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

        private static SettingsChangedEventArgs ChangedArgs(List<string> changed,
            SettingsChangeSource source)
        {
            if (changed == null || changed.Count == 0) return null;
            return new SettingsChangedEventArgs(changed.ToArray(), source);
        }

        private void RaiseSettingsChanged(SettingsChangedEventArgs args)
        {
            if (args == null) return;
            EventHandler<SettingsChangedEventArgs> handlers = SettingsChanged;
            if (handlers == null) return;
            foreach (EventHandler<SettingsChangedEventArgs> handler in handlers.GetInvocationList())
            {
                try { handler(this, args); }
                catch (Exception ex)
                {
                    Logger.Error("settings", "SettingsChanged handler failed.", ex);
                }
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

            if (settings.Models == null)
            {
                settings.Models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
