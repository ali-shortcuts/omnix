using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

namespace OMNIX.Core.Storage
{
    public enum ChatRole
    {
        User,
        Assistant,
        System
    }

    public sealed class ImageAttachment
    {
        public string FileName { get; set; }
        public byte[] PngBytes { get; set; }
        public string SourceLabel { get; set; }
    }

    public sealed class ChatTurn
    {
        public ChatRole Role { get; set; }
        public string Text { get; set; }
        public List<ImageAttachment> Images { get; set; }
        public DateTime TimestampUtc { get; set; }

        // Long prompt converted to a text file by OMNIX itself:
        // history/bubble keep only this metadata plus the short
        // summary in Text; the full prompt stays in the file under
        // prompt-attachments and is reloaded for retry.
        public string TextAttachmentFileName { get; set; }
        public int TextAttachmentChars { get; set; }
        public string TextAttachmentSha256 { get; set; }

        public bool HasTextAttachment
        {
            get { return LongPromptAttachment.IsSafeFileName(TextAttachmentFileName); }
        }

        public bool HasImages
        {
            get
            {
                return Images != null && Images.Any(i =>
                    i != null && i.PngBytes != null && i.PngBytes.Length > 0);
            }
        }
    }

    /// <summary>One saved conversation (All chats). Local only, DPAPI-encrypted
    /// with the rest of history; complete uninstall removes the history folder.</summary>
    public sealed class ChatSession
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public List<ChatTurn> Turns { get; set; }
    }

    /// <summary>
    /// Per-document chat history under %LOCALAPPDATA%\OMNIX\history.
    ///
    /// Privacy/storage rules:
    /// - history is DPAPI protected for the current Windows user before it reaches disk;
    /// - legacy plaintext .json history is migrated once and deleted only after an encrypted
    ///   replacement has been durably written;
    /// - raw Office screenshots and uploaded image bytes are request-scoped memory only and are
    ///   stripped before persistence;
    /// - history is bounded by age, message count, per-turn text, total text and file size.
    ///
    /// A process-wide I/O gate plus a named cross-process mutex prevent two
    /// Office windows (Excel/Word/PowerPoint are separate processes) from
    /// racing a replace/migration or losing each other's All-chats update
    /// in a load-modify-save cycle. A corrupt/undecryptable file is moved
    /// aside (quarantined, bounded) instead of bricking every later save
    /// or being silently overwritten, and the legacy mirror is then used
    /// as the recovery source.
    /// </summary>
    public sealed class ChatHistoryStore
    {
        private const long MaxHistoryFileBytes = 8L * 1024L * 1024L;
        private const long MaxProtectedHistoryFileBytes = 9L * 1024L * 1024L;
        private const int MaxPersistedTextChars = 2 * 1024 * 1024;
        private const int MaxPersistedTurnChars = 128 * 1024;
        private const string TruncatedMarker = "\n…[OMNIX local history truncated]…\n";

        private static readonly object IoGate = new object();
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OMNIXH01");
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OMNIX::history::v1::DPAPI");

        private readonly string _dir;

        /// <summary>One history I/O critical section: in-process gate plus
        /// named mutex for the other Office processes. Reentrant on the
        /// same thread (Monitor and named mutexes both are), so nested
        /// public calls (ClearSessions -> Delete) are safe. On mutex
        /// timeout/unavailability we proceed under the in-process gate
        /// only and log it: atomic replace still prevents a torn file,
        /// and refusing would lose the user's chat save entirely.</summary>
        private sealed class IoLease : IDisposable
        {
            private Mutex _mutex;
            private bool _gateHeld;
            public IoLease(Mutex mutex) { _mutex = mutex; _gateHeld = true; }
            public void Dispose()
            {
                if (_mutex != null)
                {
                    try { _mutex.ReleaseMutex(); } catch { }
                    try { _mutex.Dispose(); } catch { }
                    _mutex = null;
                }
                if (_gateHeld) { _gateHeld = false; Monitor.Exit(IoGate); }
            }
        }

        private IoLease AcquireIo()
        {
            Monitor.Enter(IoGate);
            Mutex mutex = null;
            try
            {
                string name = "Local\\OMNIX.ChatHistory." + ShortHash(_dir.ToLowerInvariant());
                mutex = new Mutex(false, name);
                bool acquired;
                try { acquired = mutex.WaitOne(5000); }
                catch (AbandonedMutexException) { acquired = true; } // previous holder died; we hold it now
                if (!acquired)
                {
                    Logger.Error("history",
                        "Cross-process history lock timed out; proceeding under the in-process gate only.", null);
                    mutex.Dispose();
                    return new IoLease(null);
                }
                return new IoLease(mutex);
            }
            catch (Exception ex)
            {
                Logger.Error("history", "Cross-process history lock unavailable; proceeding under the in-process gate only.", ex);
                if (mutex != null) { try { mutex.Dispose(); } catch { } }
                return new IoLease(null);
            }
        }

        private static string ShortHash(string value)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty));
                return BitConverter.ToString(h, 0, 8).Replace("-", "").ToLowerInvariant();
            }
        }

        private static readonly object SweepGate = new object();
        private static DateTime _lastSweepUtc = DateTime.MinValue;

        public ChatHistoryStore()
        {
            _dir = Path.Combine(Logger.BaseDir, "history");
            Directory.CreateDirectory(_dir);
            SweepExpiredHistoryFiles();
        }

        /// <summary>Age retention was only applied to a document when it
        /// was reopened: history files for documents never opened again
        /// stayed on disk forever, past HistoryMaxAgeDays, and the folder
        /// grew with every document ever touched. Sweep expired files
        /// (by last write = last activity) at most every 6 hours per
        /// process. Best effort: locked files are skipped, never throws.</summary>
        private void SweepExpiredHistoryFiles()
        {
            try
            {
                lock (SweepGate)
                {
                    DateTime now = DateTime.UtcNow;
                    if (now - _lastSweepUtc < TimeSpan.FromHours(6)) return;
                    _lastSweepUtc = now;
                }
                int ageDays = 30;
                try
                {
                    ageDays = Math.Max(1, Math.Min(3650,
                        SettingsManager.Instance.Settings.HistoryMaxAgeDays));
                }
                catch { }
                DateTime cutoff = DateTime.UtcNow.AddDays(-ageDays);
                foreach (string file in Directory.GetFiles(_dir))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.LastWriteTimeUtc < cutoff)
                            TryDelete(file);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static string FileFor(string docKey)
        {
            return Path.Combine(Logger.BaseDir, "history", DocKeySanitizer.Sanitize(docKey) + ".dat");
        }

        private static string LegacyFileFor(string docKey)
        {
            return Path.Combine(Logger.BaseDir, "history", DocKeySanitizer.Sanitize(docKey) + ".json");
        }

        // Files written before the collision-free Sanitize mapping.
        // Loads fall back to these; saves write the new name and remove
        // the old; delete/clear remove both (plus side files of both).
        private static string OldFileFor(string docKey)
        {
            return Path.Combine(Logger.BaseDir, "history", DocKeySanitizer.LegacySanitize(docKey) + ".dat");
        }

        private static string OldLegacyFileFor(string docKey)
        {
            return Path.Combine(Logger.BaseDir, "history", DocKeySanitizer.LegacySanitize(docKey) + ".json");
        }

        private static string ExistingPath(string preferred, string fallback)
        {
            if (File.Exists(preferred)) return preferred;
            if (!string.Equals(preferred, fallback, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(fallback))
                return fallback;
            return preferred;
        }

        private void DeleteAllVariants(string docKey)
        {
            foreach (string path in new[]
            {
                FileFor(docKey), LegacyFileFor(docKey),
                OldFileFor(docKey), OldLegacyFileFor(docKey)
            })
            {
                TryDelete(path);
                SweepSideFiles(path);
            }
        }

        public List<ChatTurn> Load(string docKey)
        {
            using (AcquireIo())
            {
                return LoadLocked(docKey);
            }
        }

        private List<ChatTurn> LoadLocked(string docKey)
        {
            try
            {
                string encryptedPath = ExistingPath(FileFor(docKey), OldFileFor(docKey));
                if (File.Exists(encryptedPath))
                {
                    try { return ApplyCaps(LoadEncrypted(encryptedPath)); }
                    catch (Exception ex)
                    {
                        // Corrupt/undecryptable (torn write, file copied from
                        // another Windows user, hand-edited): quarantine it
                        // so the next save cannot silently overwrite the
                        // only copy, then fall through to the legacy mirror.
                        // A transient I/O failure (locked by AV/backup)
                        // must NOT quarantine a healthy file.
                        if (!IsCorruption(ex)) throw;
                        QuarantineCorrupt(encryptedPath, ex);
                    }
                }

                string legacyPath = ExistingPath(LegacyFileFor(docKey), OldLegacyFileFor(docKey));
                if (!File.Exists(legacyPath))
                    return new List<ChatTurn>();

                List<ChatTurn> legacy;
                try { legacy = ApplyCaps(LoadLegacyJson(legacyPath)); }
                catch (Exception ex)
                {
                    if (!IsCorruption(ex)) throw;
                    QuarantineCorrupt(legacyPath, ex);
                    return new List<ChatTurn>();
                }
                if (SaveLocked(docKey, legacy))
                {
                    TryDelete(legacyPath);
                    Logger.Startup("legacy plaintext chat history migrated to current-user DPAPI storage");
                }
                else
                {
                    Logger.Error("history",
                        "Legacy history was loaded but encrypted migration did not complete; plaintext source was preserved to avoid data loss.",
                        null);
                }
                return legacy;
            }
            catch (Exception ex)
            {
                Logger.Error("history", "Failed to load local chat history.", ex);
                return new List<ChatTurn>();
            }
        }

        private static List<ChatTurn> LoadEncrypted(string path)
        {
            var file = new FileInfo(path);
            if (file.Length > MaxProtectedHistoryFileBytes)
                throw new InvalidDataException("Encrypted history file exceeded the 9 MB safety limit.");

            byte[] blob = File.ReadAllBytes(path);
            if (blob.Length <= Magic.Length || !StartsWith(blob, Magic))
                throw new InvalidDataException("Encrypted history header is invalid.");

            byte[] protectedPayload = new byte[blob.Length - Magic.Length];
            Buffer.BlockCopy(blob, Magic.Length, protectedPayload, 0, protectedPayload.Length);
            byte[] plain = null;
            try
            {
                #if OMNIX_PURE_TEST
                plain = protectedPayload;
#else
                plain = ProtectedData.Unprotect(protectedPayload, Entropy, DataProtectionScope.CurrentUser);
#endif
                if (plain.LongLength > MaxHistoryFileBytes)
                    throw new InvalidDataException("Decrypted history payload exceeded the 8 MB safety limit.");

                string json = Encoding.UTF8.GetString(plain);
                return JsonConvert.DeserializeObject<List<ChatTurn>>(json,
                    new JsonSerializerSettings { MaxDepth = 16 }) ?? new List<ChatTurn>();
            }
            finally
            {
                Array.Clear(protectedPayload, 0, protectedPayload.Length);
                if (plain != null) Array.Clear(plain, 0, plain.Length);
                Array.Clear(blob, 0, blob.Length);
            }
        }

        private static List<ChatTurn> LoadLegacyJson(string path)
        {
            var file = new FileInfo(path);
            if (file.Length > MaxHistoryFileBytes)
                throw new InvalidDataException("Legacy history file exceeded the 8 MB safety limit.");

            byte[] encoded = File.ReadAllBytes(path);
            try
            {
                string json = Encoding.UTF8.GetString(encoded);
                return JsonConvert.DeserializeObject<List<ChatTurn>>(json,
                    new JsonSerializerSettings { MaxDepth = 16 }) ?? new List<ChatTurn>();
            }
            finally
            {
                Array.Clear(encoded, 0, encoded.Length);
            }
        }

        /// <summary>Returns false when the history was not durably written,
        /// so callers never discard the in-memory chat on a failed save.</summary>
        public bool Save(string docKey, List<ChatTurn> turns)
        {
            using (AcquireIo())
            {
                return SaveLocked(docKey, turns);
            }
        }

        private bool SaveLocked(string docKey, List<ChatTurn> turns)
        {
            string tmp = null;
            byte[] plain = null;
            byte[] protectedPayload = null;
            byte[] fileBytes = null;
            try
            {
                Directory.CreateDirectory(_dir);
                string path = FileFor(docKey);
                var persistable = ApplyCaps(turns).Select(CloneForPersistence).ToList();
                string json = JsonConvert.SerializeObject(persistable, Formatting.None);
                plain = Encoding.UTF8.GetBytes(json);
                if (plain.LongLength > MaxHistoryFileBytes)
                {
                    Logger.Error("history", "Bounded history serialization still exceeded the file safety limit; save skipped.", null);
                    return false;
                }

                #if OMNIX_PURE_TEST
                protectedPayload = plain;
#else
                protectedPayload = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
#endif
                fileBytes = Concat(Magic, protectedPayload);
                if (fileBytes.LongLength > MaxProtectedHistoryFileBytes)
                {
                    Logger.Error("history", "Protected history serialization exceeded the encrypted file safety limit; save skipped.", null);
                    return false;
                }

                SweepOrphanTemps(path);
                tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(fileBytes, 0, fileBytes.Length);
                    stream.Flush(true);
                }

                if (File.Exists(path))
                {
                    // Same-volume atomic replacement prevents delete-then-move gaps that can lose
                    // the previous encrypted history if Office exits during a save.
                    File.Replace(tmp, path, null);
                }
                else
                {
                    File.Move(tmp, path);
                }
                tmp = null;

                // A normal save also cleans up a stale pre-migration plaintext file, but only after
                // the encrypted replacement is successfully committed.
                TryDelete(LegacyFileFor(docKey));
                // Pre-collision-fix filename: the new file supersedes it.
                if (!string.Equals(OldFileFor(docKey), path, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(OldFileFor(docKey));
                    SweepSideFiles(OldFileFor(docKey));
                }
                TryDelete(OldLegacyFileFor(docKey));
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("history", "Failed to save encrypted local chat history.", ex);
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tmp)) TryDelete(tmp);
                if (plain != null) Array.Clear(plain, 0, plain.Length);
                if (protectedPayload != null) Array.Clear(protectedPayload, 0, protectedPayload.Length);
                if (fileBytes != null) Array.Clear(fileBytes, 0, fileBytes.Length);
            }
        }

        // ---- Multi-chat sessions (All chats, newest 30 per document) ----
        public const int MaxSessions = 30;
        private static string SessionsKey(string docKey) { return (docKey ?? "unnamed") + "|sessions"; }

        public List<ChatSession> LoadSessions(string docKey)
        {
            using (AcquireIo())
            {
                try
                {
                    // Null means "no usable sessions file" (missing, or
                    // corrupt and quarantined): only then may the legacy
                    // single conversation be migrated/recovered. A valid
                    // but empty sessions file must not resurrect a chat
                    // the user cleared.
                    var list = LoadSessionsLocked(docKey);
                    if (list != null) return list;
                    var legacy = LoadLocked(docKey);
                    if (legacy.Count == 0) return new List<ChatSession>();
                    var migrated = new List<ChatSession> { MakeSession(null, legacy) };
                    try
                    {
                        if (!SaveSessionsLocked(docKey, migrated))
                            Logger.Error("history",
                                "Legacy chat migration save failed; legacy history was preserved and migration will retry on next load.",
                                null);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("history",
                            "Legacy chat recovered but All-chats migration save failed; will retry on next load.",
                            ex);
                    }
                    return migrated;
                }
                catch (Exception ex)
                {
                    Logger.Error("history", "Failed to load chat sessions.", ex);
                    return new List<ChatSession>();
                }
            }
        }

        /// <summary>
        /// Durably saves one session. Returns false on any failure (corrupt or
        /// unreadable sessions file, oversize payload, I/O error, or the
        /// session being trimmed by the caps) so the caller keeps the chat
        /// open instead of silently discarding it. A null/empty session, or
        /// one whose turns have all aged out under the retention caps, has
        /// nothing to persist and returns true.
        /// </summary>
        public bool SaveSession(string docKey, ChatSession session)
        {
            if (session == null) return true;
            if (session.Turns == null || session.Turns.Count == 0)
            {
                // A chat whose turns were all cleared must not leave its
                // stale saved copy behind in All chats.
                if (!string.IsNullOrEmpty(session.Id))
                    return DeleteSession(docKey, session.Id);
                return true;
            }
            using (AcquireIo())
            {
                try
                {
                    var clone = CloneSession(session);
                    if (clone.Turns.Count == 0) return true;
                    if (string.IsNullOrWhiteSpace(clone.Id))
                        clone.Id = Guid.NewGuid().ToString("N");
                    var list = LoadSessionsLocked(docKey) ?? new List<ChatSession>();
                    list.RemoveAll(x => x.Id == clone.Id);
                    list.Add(clone);
                    return SaveSessionsLocked(docKey, list, clone.Id);
                }
                catch (Exception ex)
                {
                    Logger.Error("history", "Failed to save chat session.", ex);
                    return false;
                }
            }
        }

        /// <summary>
        /// Deletes one session and reports whether it is really gone,
        /// including the legacy single-conversation mirror: when the deleted
        /// chat is the one mirrored there, that file is removed too, so the
        /// chat cannot resurrect through the legacy load fallback once the
        /// sessions file is empty/absent. False means the chat may still be
        /// on disk and the caller must not pretend it was deleted.
        /// </summary>
        public bool DeleteSession(string docKey, string sessionId)
        {
            using (AcquireIo())
            {
                try
                {
                    var list = LoadSessionsLocked(docKey) ?? new List<ChatSession>();
                    var deleted = list.FirstOrDefault(x => x.Id == sessionId);
                    // Deleting an id that is not there must not wipe
                    // the legacy recovery mirror as a side effect.
                    if (deleted == null) return true;
                    list.RemoveAll(x => x.Id == sessionId);
                    bool ok;
                    if (list.Count == 0)
                    {
                        // Same completeness as clear-all: quarantined
                        // copies, orphan temps, legacy plaintext and
                        // pre-fix filenames hold the same conversation
                        // and must not survive deleting the last chat.
                        ok = ClearSessions(docKey);
                    }
                    else
                    {
                        ok = SaveSessionsLocked(docKey, list);
                        if (ok) ok = TryDelete(LegacyFileFor(SessionsKey(docKey)));
                        if (ok && deleted != null)
                            ok = DeleteLegacyMirrorIfMatchesLocked(docKey, deleted);
                    }
                    if (!ok)
                        Logger.Error("history",
                            "Chat session could not be fully deleted; it may reappear in All chats.", null);
                    return ok;
                }
                catch (Exception ex)
                {
                    Logger.Error("history", "Failed to delete chat session.", ex);
                    return false;
                }
            }
        }

        /// <summary>Deletes every session plus the legacy mirror, verifying
        /// each file is actually gone. False = something may resurrect.</summary>
        public bool ClearSessions(string docKey)
        {
            using (AcquireIo())
            {
                bool ok = TryDelete(FileFor(SessionsKey(docKey)));
                ok &= TryDelete(LegacyFileFor(SessionsKey(docKey)));
                ok &= DeleteLegacySingleLocked(docKey);
                // Quarantined corrupt copies and orphan temps hold the
                // same conversations; clear-all must remove them too.
                SweepSideFiles(FileFor(SessionsKey(docKey)));
                SweepSideFiles(LegacyFileFor(SessionsKey(docKey)));
                DeleteAllVariants(SessionsKey(docKey));
                if (!ok)
                    Logger.Error("history",
                        "Chat sessions could not be fully cleared; a chat may reappear in All chats.", null);
                return ok;
            }
        }

        private bool DeleteLegacySingleLocked(string docKey)
        {
            bool ok = TryDelete(FileFor(docKey));
            ok &= TryDelete(LegacyFileFor(docKey));
            ok &= TryDelete(FileFor(docKey) + ".tmp");
            return ok;
        }

        // The legacy single-conversation file mirrors whichever chat was
        // current when it was written. Remove it only when its turns are
        // the deleted session's (or it holds nothing readable), never when
        // it mirrors a different, still-live chat.
        private bool DeleteLegacyMirrorIfMatchesLocked(string docKey, ChatSession deleted)
        {
            if (!File.Exists(FileFor(docKey)) && !File.Exists(LegacyFileFor(docKey)))
                return true;
            var legacyTurns = LoadLocked(docKey);
            if (legacyTurns.Count > 0 && !TurnsMatch(legacyTurns, deleted.Turns))
                return true;
            return DeleteLegacySingleLocked(docKey);
        }

        private static bool TurnsMatch(List<ChatTurn> a, List<ChatTurn> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] == null || b[i] == null) return false;
                if (a[i].Role != b[i].Role) return false;
                if (!string.Equals(a[i].Text ?? string.Empty,
                        b[i].Text ?? string.Empty, StringComparison.Ordinal))
                    return false;
                // Future timestamps are clamped to "now" on each load, so
                // allow a small tolerance instead of exact equality.
                if (Math.Abs((a[i].TimestampUtc - b[i].TimestampUtc).TotalSeconds) > 5)
                    return false;
            }
            return true;
        }

        /// <summary>Null when there is no usable sessions file (missing or
        /// corrupt-and-quarantined); otherwise the normalized list, which
        /// may legitimately be empty.</summary>
        private List<ChatSession> LoadSessionsLocked(string docKey)
        {
            string path = ExistingPath(FileFor(SessionsKey(docKey)),
                OldFileFor(SessionsKey(docKey)));
            if (!File.Exists(path)) return null;
            try
            {
                string json = DecryptFileToJson(path);
                return NormalizeSessions(JsonConvert.DeserializeObject<List<ChatSession>>(json,
                    new JsonSerializerSettings { MaxDepth = 16 }) ?? new List<ChatSession>());
            }
            catch (Exception ex)
            {
                if (!IsCorruption(ex)) throw;
                QuarantineCorrupt(path, ex);
                return null;
            }
        }

        private bool SaveSessionsLocked(string docKey, List<ChatSession> sessions,
            string mustRetainId = null)
        {
            var list = NormalizeSessions(sessions).Select(CloneSession).ToList();
            if (!string.IsNullOrWhiteSpace(mustRetainId)
                && !list.Any(x => x.Id == mustRetainId))
            {
                Logger.Error("history",
                    "Chat session was trimmed by history caps and was not saved.", null);
                return false;
            }
            // Serialize each session exactly once and drop oldest (list is
            // newest-first) until the joined payload fits. Re-serializing
            // the whole list per dropped session made a full 30-chat save
            // quadratic in total history size on the UI thread.
            var parts = list.Select(x => JsonConvert.SerializeObject(x, Formatting.None)).ToList();
            var sizes = parts.Select(x => (long)Encoding.UTF8.GetByteCount(x)).ToList();
            long total = 2 + sizes.Sum() + Math.Max(0, parts.Count - 1); // brackets + commas
            int dropped = 0;
            while (parts.Count > 1 && total > MaxHistoryFileBytes)
            {
                // Drop oldest first, but never the session this save
                // exists to preserve.
                int removeAt = parts.Count - 1;
                if (list[removeAt].Id == mustRetainId) removeAt--;
                if (removeAt < 0) break;
                total -= sizes[removeAt] + 1;
                parts.RemoveAt(removeAt);
                sizes.RemoveAt(removeAt);
                list.RemoveAt(removeAt);
                dropped++;
            }
            if (parts.Count > 1 && total > MaxHistoryFileBytes)
            {
                Logger.Error("history",
                    "Chat sessions payload exceeded the file safety limit; save skipped.", null);
                return false;
            }
            if (dropped > 0)
                Logger.Error("history",
                    "All-chats size cap reached; dropped " + dropped + " oldest chat(s) to fit the local history limit.", null);
            if (parts.Count == 1 && total > MaxHistoryFileBytes)
            {
                // One chat alone can still exceed the cap when JSON escaping
                // inflates its text (control characters escape 6x). Shrink
                // it (oldest turns first, then the remaining text) instead
                // of silently saving nothing.
                var single = ShrinkSessionToFit(list[0]);
                if (single == null)
                {
                    Logger.Error("history", "Single chat still exceeded the history size limit; session save skipped.", null);
                    return false;
                }
                parts[0] = single;
            }
            string json = "[" + string.Join(",", parts.ToArray()) + "]";
            EncryptJsonToFile(FileFor(SessionsKey(docKey)), json);
            string oldPath = OldFileFor(SessionsKey(docKey));
            if (!string.Equals(oldPath, FileFor(SessionsKey(docKey)),
                    StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(oldPath);
                SweepSideFiles(oldPath);
            }
            return true;
        }

        private static string ShrinkSessionToFit(ChatSession session)
        {
            var turns = session.Turns;
            while (turns.Count > 1)
            {
                string probe = JsonConvert.SerializeObject(session, Formatting.None);
                if (Encoding.UTF8.GetByteCount(probe) <= MaxHistoryFileBytes) return probe;
                turns.RemoveAt(0);
            }
            while (turns.Count == 1 && !string.IsNullOrEmpty(turns[0].Text))
            {
                string probe = JsonConvert.SerializeObject(session, Formatting.None);
                if (Encoding.UTF8.GetByteCount(probe) <= MaxHistoryFileBytes) return probe;
                string text = turns[0].Text;
                turns[0].Text = TruncatePreservingEnds(text, Math.Max(0, text.Length / 2));
                if (turns[0].Text.Length >= text.Length) break;
            }
            string final = JsonConvert.SerializeObject(session, Formatting.None);
            return Encoding.UTF8.GetByteCount(final) <= MaxHistoryFileBytes ? final : null;
        }

        private List<ChatSession> NormalizeSessions(List<ChatSession> source)
        {
            DateTime now = DateTime.UtcNow;
            var list = (source ?? new List<ChatSession>())
                .Where(x => x != null && x.Turns != null && x.Turns.Count > 0)
                .Select(x =>
                {
                    // Caps first, then drop sessions whose turns all aged
                    // out: deriving dates from Turns[0] before that check
                    // threw and made every later load/save fail.
                    x.Turns = ApplyCaps(x.Turns);
                    return x;
                })
                .Where(x => x.Turns.Count > 0)
                .Select(x =>
                {
                    x.Id = IsUsableSessionId(x.Id) ? x.Id.Trim() : Guid.NewGuid().ToString("N");
                    if (x.CreatedUtc == default(DateTime)) x.CreatedUtc = x.Turns[0].TimestampUtc;
                    if (x.UpdatedUtc == default(DateTime)) x.UpdatedUtc = x.Turns[x.Turns.Count - 1].TimestampUtc;
                    // A future timestamp (clock skew/hand-edited file)
                    // would pin the chat at the top of All chats forever
                    // and evict real chats at the 30 cap; clamp like turns.
                    if (x.CreatedUtc > now) x.CreatedUtc = now;
                    if (x.UpdatedUtc > now) x.UpdatedUtc = now;
                    if (x.CreatedUtc > x.UpdatedUtc) x.CreatedUtc = x.UpdatedUtc;
                    // An invisible-only stored title is no
                    // title: derive from the turns instead.
                    x.Title = SafeLabel(x.Title, 80);
                    if (x.Title.Length == 0)
                        x.Title = DeriveTitle(x.Turns);
                    return x;
                })
                .OrderByDescending(x => x.UpdatedUtc)
                .ToList();
            // Duplicate ids (hand-edited/merged file) make open/delete
            // ambiguous; keep the newest copy of each id.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            list = list.Where(x => seen.Add(x.Id)).Take(MaxSessions).ToList();
            return list;
        }

        private static bool IsUsableSessionId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Trim().Length > 128) return false;
            foreach (char c in id)
                if (char.IsControl(c)) return false;
            return true;
        }

        private ChatSession CloneSession(ChatSession s)
        {
            return new ChatSession
            {
                Id = s.Id,
                Title = SafeLabel(s.Title ?? DeriveTitle(s.Turns), 80),
                CreatedUtc = s.CreatedUtc,
                UpdatedUtc = s.UpdatedUtc,
                Turns = ApplyCaps(s.Turns).Select(CloneForPersistence).ToList()
            };
        }

        public static ChatSession MakeSession(string id, List<ChatTurn> turns)
        {
            var list = turns ?? new List<ChatTurn>();
            DateTime now = DateTime.UtcNow;
            DateTime created, updated;
            SessionTimestampRange(list, now, out created, out updated);
            return new ChatSession
            {
                // Trim like NormalizeSessions does on load: an
                // untrimmed id made open/delete miss the same
                // session after a reload.
                Id = string.IsNullOrWhiteSpace(id)
                    ? Guid.NewGuid().ToString("N") : id.Trim(),
                Title = DeriveTitle(list),
                CreatedUtc = created,
                UpdatedUtc = updated,
                Turns = list
            };
        }

        // Session dates from the turns themselves: null
        // turns, default (unset) timestamps, out-of-order
        // turns and future clock-skew stamps all used to
        // throw or pin the chat wrong in All chats. Valid
        // stamps clamp to now; the range is min..max; no
        // valid stamp means now.
        private static void SessionTimestampRange(
            List<ChatTurn> turns, DateTime now,
            out DateTime created, out DateTime updated)
        {
            created = now;
            updated = now;
            bool any = false;
            foreach (var turn in turns)
            {
                if (turn == null ||
                    turn.TimestampUtc == default(DateTime))
                    continue;
                DateTime stamp = turn.TimestampUtc > now
                    ? now : turn.TimestampUtc;
                if (!any || stamp < created) created = stamp;
                if (!any || stamp > updated) updated = stamp;
                any = true;
            }
        }

        public static string DeriveTitle(List<ChatTurn> turns)
        {
            var list = turns ?? new List<ChatTurn>();
            // First turn whose text still says something
            // after invisible/bidi controls are stripped: an
            // invisible-only first message used to title the
            // chat with nothing, and a bidi override in the
            // title spoofed the All-chats list.
            foreach (bool userOnly in new[] { true, false })
            {
                foreach (var turn in list)
                {
                    if (turn == null ||
                        (userOnly && turn.Role != ChatRole.User) ||
                        string.IsNullOrWhiteSpace(turn.Text))
                        continue;
                    string oneLine = string.Join(" ",
                        turn.Text.Split(
                            new[] { '\r', '\n', '\t', '\u000B',
                                    '\u000C', '\u0085',
                                    '\u2028', '\u2029' },
                            StringSplitOptions.RemoveEmptyEntries))
                        .Trim();
                    string title = SafeLabel(oneLine, 60);
                    if (title.Length > 0) return title;
                }
            }
            return string.Empty;
        }

        // Bidi overrides/isolates and invisible format
        // marks have no place in a one-line title. ZWNJ/ZWJ
        // stay: legitimate Persian orthography and emoji.
        private static string StripTitleInvisibles(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if ((c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    (c >= '\uFE00' && c <= '\uFE0F') ||
                    c == '\u200E' || c == '\u200F' ||
                    c == '\u061C' || c == '\uFEFF' ||
                    c == '\u200B' || c == '\u2060' ||
                    c == '\u00AD')
                    continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private string DecryptFileToJson(string path)
        {
            var file = new FileInfo(path);
            if (file.Length > MaxProtectedHistoryFileBytes)
                throw new InvalidDataException("Encrypted history file exceeded the safety limit.");
            byte[] blob = File.ReadAllBytes(path);
            if (blob.Length <= Magic.Length || !StartsWith(blob, Magic))
                throw new InvalidDataException("Encrypted history header is invalid.");
            byte[] payload = new byte[blob.Length - Magic.Length];
            Buffer.BlockCopy(blob, Magic.Length, payload, 0, payload.Length);
            byte[] plain = null;
            try
            {
                #if OMNIX_PURE_TEST
                plain = payload;
#else
                plain = ProtectedData.Unprotect(payload, Entropy, DataProtectionScope.CurrentUser);
#endif
                if (plain.LongLength > MaxHistoryFileBytes)
                    throw new InvalidDataException("Decrypted history payload exceeded the 8 MB safety limit.");
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                Array.Clear(payload, 0, payload.Length);
                if (plain != null) Array.Clear(plain, 0, plain.Length);
                Array.Clear(blob, 0, blob.Length);
            }
        }

        private void EncryptJsonToFile(string path, string json)
        {
            Directory.CreateDirectory(_dir);
            byte[] plain = Encoding.UTF8.GetBytes(json);
            byte[] payload = null; byte[] fileBytes = null; string tmp = null;
            try
            {
                #if OMNIX_PURE_TEST
                payload = plain;
#else
                payload = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
#endif
                fileBytes = Concat(Magic, payload);
                SweepOrphanTemps(path);
                tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(fileBytes, 0, fileBytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                tmp = null;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tmp)) TryDelete(tmp);
                Array.Clear(plain, 0, plain.Length);
                if (payload != null) Array.Clear(payload, 0, payload.Length);
                if (fileBytes != null) Array.Clear(fileBytes, 0, fileBytes.Length);
            }
        }


        /// <summary>Deletes the legacy single-conversation history and
        /// verifies the files are gone; false means it may reappear.</summary>
        public bool Delete(string docKey)
        {
            using (AcquireIo())
            {
                try
                {
                    bool ok = DeleteLegacySingleLocked(docKey);
                    // Orphan temps and quarantined corrupt copies hold the
                    // same conversation; deletion must remove them too.
                    SweepSideFiles(FileFor(docKey));
                    SweepSideFiles(LegacyFileFor(docKey));
                    DeleteAllVariants(docKey);
                    if (!ok)
                        Logger.Error("history",
                            "Local chat history could not be fully deleted; it may reappear.", null);
                    return ok;
                }
                catch (Exception ex)
                {
                    Logger.Error("history", "Failed to delete local chat history.", ex);
                    return false;
                }
            }
        }

        private static bool IsCorruption(Exception ex)
        {
            return ex is InvalidDataException
                || ex is CryptographicException
                || ex is JsonException
                || ex is FormatException;
        }

        /// <summary>Move a corrupt/undecryptable history file aside (never
        /// delete it outright, never let the next save overwrite it) and
        /// keep at most the two newest quarantines per history file so
        /// repeated corruption cannot grow the folder without bound.
        /// Caller holds the I/O lease.</summary>
        private void QuarantineCorrupt(string path, Exception cause)
        {
            try
            {
                if (!File.Exists(path)) return;
                string aside = path + ".corrupt-" + Guid.NewGuid().ToString("N") + ".dat";
                File.Move(path, aside);
                Logger.Error("history",
                    "Local chat history was corrupt or undecryptable and was quarantined for recovery; starting from the remaining local copy.",
                    cause);
                var quarantines = SideFiles(path, ".corrupt-")
                    .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
                for (int i = 2; i < quarantines.Count; i++)
                    TryDelete(quarantines[i].FullName);
            }
            catch (Exception ex)
            {
                Logger.Error("history", "Failed to quarantine corrupt local chat history.", ex);
            }
        }

        private List<FileInfo> SideFiles(string path, string marker)
        {
            var result = new List<FileInfo>();
            try
            {
                string dir = Path.GetDirectoryName(path);
                string prefix = Path.GetFileName(path) + marker;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return result;
                foreach (string file in Directory.GetFiles(dir))
                {
                    if (Path.GetFileName(file).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        result.Add(new FileInfo(file));
                }
            }
            catch { }
            return result;
        }

        /// <summary>Delete orphan temp files for one history file. Caller
        /// holds the I/O lease, so no live writer can own them; they are
        /// leftovers of a crash during save and hold encrypted history.</summary>
        private void SweepOrphanTemps(string path)
        {
            foreach (var file in SideFiles(path, "."))
                if (file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    TryDelete(file.FullName);
        }

        private void SweepSideFiles(string path)
        {
            foreach (var file in SideFiles(path, "."))
                TryDelete(file.FullName);
        }

        private List<ChatTurn> ApplyCaps(IEnumerable<ChatTurn> source)
        {
            var list = source != null ? source.Where(t => t != null).ToList() : new List<ChatTurn>();
            var settings = SettingsManager.Instance.Settings;
            // Defensive ceilings at the use site too: AddDays(int.MaxValue)
            // throws, which used to make every history load return empty.
            int ageDays = Math.Max(1, Math.Min(3650, settings.HistoryMaxAgeDays));
            DateTime now = DateTime.UtcNow;
            DateTime cutoff = now.AddDays(-ageDays);
            // A future timestamp (clock skew/hand-edited file) would never
            // age out; clamp it to now so retention still applies.
            foreach (var turn in list)
                if (turn.TimestampUtc > now) turn.TimestampUtc = now;
            var trimmed = list.Where(t => t.TimestampUtc >= cutoff).ToList();
            int max = Math.Max(10, Math.Min(10000, settings.HistoryMaxMessages));
            if (trimmed.Count > max)
                trimmed = trimmed.Skip(trimmed.Count - max).ToList();
            return ApplyTextBudget(trimmed);
        }

        private static List<ChatTurn> ApplyTextBudget(List<ChatTurn> source)
        {
            var newestFirst = new List<ChatTurn>();
            int remaining = MaxPersistedTextChars;

            for (int i = source.Count - 1; i >= 0 && remaining > 0; i--)
            {
                var turn = source[i];
                if (turn == null) continue;

                int cap = Math.Min(MaxPersistedTurnChars, remaining);
                string text = TruncatePreservingEnds(turn.Text, cap);
                newestFirst.Add(new ChatTurn
                {
                    // An out-of-range role from a hand-edited/foreign file
                    // must not be replayed to providers as a user turn.
                    Role = Enum.IsDefined(typeof(ChatRole), turn.Role)
                        ? turn.Role : ChatRole.Assistant,
                    Text = text,
                    // Metadata only, capped: image bytes are request-scoped
                    // and a legacy/hand-edited file must not resurrect them
                    // (or an unbounded attachment list) into memory.
                    Images = CloneImageMetadata(turn.Images),
                    TimestampUtc = turn.TimestampUtc,
                    TextAttachmentFileName = SafeTextAttachmentName(turn),
                    TextAttachmentChars = SafeTextAttachmentChars(turn),
                    TextAttachmentSha256 = SafeTextAttachmentSha(turn)
                });
                remaining -= text != null ? text.Length : 0;
            }

            newestFirst.Reverse();
            return newestFirst;
        }

        private const int MaxImageMetadataPerTurn = 8;

        private static List<ImageAttachment> CloneImageMetadata(List<ImageAttachment> images)
        {
            if (images == null || images.Count == 0) return null;
            return images
                .Where(i => i != null)
                .Take(MaxImageMetadataPerTurn)
                .Select(i => new ImageAttachment
                {
                    FileName = SafeLabel(i.FileName, 160),
                    SourceLabel = SafeLabel(i.SourceLabel, 80),
                    PngBytes = null
                })
                .ToList();
        }

        // A hand-edited history file must not resurrect a path or an
        // unbounded claim: only a plain prompt-*.txt name, a capped
        // count and a 64-hex digest survive persistence.
        private static string SafeTextAttachmentName(ChatTurn turn)
        {
            return turn != null &&
                   LongPromptAttachment.IsSafeFileName(turn.TextAttachmentFileName)
                ? turn.TextAttachmentFileName : null;
        }

        private static int SafeTextAttachmentChars(ChatTurn turn)
        {
            if (SafeTextAttachmentName(turn) == null) return 0;
            return Math.Max(0, Math.Min(
                LongPromptAttachment.MaxAttachmentChars,
                turn.TextAttachmentChars));
        }

        private static string SafeTextAttachmentSha(ChatTurn turn)
        {
            if (SafeTextAttachmentName(turn) == null ||
                string.IsNullOrEmpty(turn.TextAttachmentSha256) ||
                turn.TextAttachmentSha256.Length != 64)
                return null;
            foreach (char c in turn.TextAttachmentSha256)
            {
                bool hex = (c >= '0' && c <= '9') ||
                           (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return null;
            }
            return turn.TextAttachmentSha256.ToLowerInvariant();
        }

        private static ChatTurn CloneForPersistence(ChatTurn turn)
        {
            return new ChatTurn
            {
                Role = turn.Role,
                Text = turn.Text,
                TimestampUtc = turn.TimestampUtc,
                // Retain descriptive metadata only. No image bytes persisted.
                Images = CloneImageMetadata(turn.Images),
                TextAttachmentFileName = SafeTextAttachmentName(turn),
                TextAttachmentChars = SafeTextAttachmentChars(turn),
                TextAttachmentSha256 = SafeTextAttachmentSha(turn)
            };
        }

        private static string TruncatePreservingEnds(string value, int maxChars)
        {
            value = value ?? string.Empty;
            if (maxChars <= 0) return string.Empty;
            if (value.Length <= maxChars) return value;
            if (maxChars <= TruncatedMarker.Length + 2) return value.Substring(value.Length - maxChars, maxChars);

            int available = maxChars - TruncatedMarker.Length;
            int head = available / 2;
            int tail = available - head;
            if (head > 0 && char.IsHighSurrogate(value[head - 1])) head--;
            int tailStart = value.Length - tail;
            if (tailStart > 0 && tailStart < value.Length && char.IsLowSurrogate(value[tailStart]))
                tailStart++;
            return value.Substring(0, head) + TruncatedMarker +
                   value.Substring(tailStart, value.Length - tailStart);
        }

        private static string SafeLabel(string value, int max)
        {
            value = StripTitleInvisibles(value);
            // Titles/labels are single-line UI text; control characters
            // (including newlines from a hand-edited file) become spaces.
            char[] chars = value.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (char.IsControl(chars[i])) chars[i] = ' ';
            value = new string(chars).Trim();
            if (value.Length <= max) return value;
            int cut = max;
            if (cut > 0 && char.IsHighSurrogate(value[cut - 1])) cut--;
            return value.Substring(0, cut);
        }

        private static bool StartsWith(byte[] blob, byte[] prefix)
        {
            if (blob == null || prefix == null || blob.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (blob[i] != prefix[i]) return false;
            return true;
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            var result = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, result, 0, a.Length);
            Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
            return result;
        }

        // True only when the file is verified gone, so delete/clear
        // callers can report a chat that would otherwise resurrect.
        // Best-effort callers may ignore the result.
        private static bool TryDelete(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return !File.Exists(path);
            }
            catch { return false; }
        }
    }

}
