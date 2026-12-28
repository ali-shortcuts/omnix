using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Storage;

// Bug-hunt lane: settings/persistence/secrets + monitor redaction.
// Regression tests for: oversized settings bricking stored keys,
// uncapped persisted strings, case-duplicate model maps, trailing
// data in settings.dat, future-schema routine-save overwrite,
// known-secret redaction cap silently stopping registration,
// log rotation stalling on a locked backup (unbounded growth),
// cap-before-redact secret straddle, and history filename collisions.
internal static class SettingsPersistenceBughuntTests
{
    private static Action<bool, string> _check;

    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++)
                result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes.Length == 0 || protectedBytes[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-bughunt-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        OversizedAndControlKeysRejected();
        PersistedStringsCappedAndMapsNormalized();
        TrailingDataIsCorrupt();
        FutureSchemaRoutineSaveRefused();
        KnownSecretEvictionKeepsCurrentKey();
        LogRotationStallTruncates();
        RedactBeforeCapStraddle();
        DocKeySanitizeCollisions();
        ChatStorageSourceContracts();
    }

    private static void OversizedAndControlKeysRejected()
    {
        string path = Path.Combine(TempDir(), "settings.dat");
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            host.SetApiKey("groq", "gsk-real-key-1234567890");
            _check(host.GetApiKey("groq") == "gsk-real-key-1234567890",
                "bughunt-settings: normal key stored");
            host.SetApiKey("groq", new string('k', SettingsManager.MaxApiKeyChars + 1));
            _check(host.GetApiKey("groq") == "gsk-real-key-1234567890" &&
                   !host.LastSaveSucceeded,
                "bughunt-settings: oversized key paste rejected, previous key kept");
            host.SetApiKey("groq", "abc\r\nInjected: value");
            _check(host.GetApiKey("groq") == "gsk-real-key-1234567890",
                "bughunt-settings: control-char key rejected");
            host.SetApiKey("groq", new string('k', SettingsManager.MaxApiKeyChars));
            _check(host.GetApiKey("groq").Length == SettingsManager.MaxApiKeyChars &&
                   host.LastSaveSucceeded,
                "bughunt-settings: max-size key accepted and saved");
        }
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            _check(host.GetApiKey("groq") != null &&
                   host.GetApiKey("groq").Length == SettingsManager.MaxApiKeyChars,
                "bughunt-settings: max-size key survives reload (not bricked)");
        }
    }

    private static void PersistedStringsCappedAndMapsNormalized()
    {
        string path = Path.Combine(TempDir(), "settings.dat");
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            host.Settings.Models = new Dictionary<string, string>
            {
                { "Gemini", "" },
                { "gemini", "gemini-x" },
                { "groq", new string('m', 100000) }
            };
            host.Settings.SavedModels = new Dictionary<string, List<string>>
            {
                { "Groq", new List<string> { "a-model", "A-MODEL", new string('s', 5000) } }
            };
            host.Settings.BusinessLocale = new string('b', 100000);
            host.Settings.CustomProvider.Model = new string('c', 100000);
            host.Save();
            _check(host.LastSaveSucceeded,
                "bughunt-settings: huge persisted strings save capped, not bricked");
            _check(new FileInfo(path).Length < 1024 * 1024,
                "bughunt-settings: settings.dat stays far under loader gate");
        }
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            string model;
            _check(host.Settings.Models.TryGetValue("GEMINI", out model) &&
                   model == "gemini-x" && host.Settings.Models.Count == 2,
                "bughunt-settings: case-duplicate model keys merged, non-empty kept");
            _check(host.Settings.Models["groq"].Length <= 512 &&
                   host.Settings.BusinessLocale.Length <= 512 &&
                   host.Settings.CustomProvider.Model.Length <= 512,
                "bughunt-settings: persisted string lengths capped on reload");
            List<string> saved;
            // net0107: model ids dedupe ordinally (case variants are
            // distinct models), exact duplicates still collapse.
            // Model ids are case-sensitive: a-model and A-MODEL are
            // distinct entries, both kept; lengths still capped.
            _check(host.Settings.SavedModels.TryGetValue("groq", out saved) &&
                   saved.Count == 3 && saved[2].Length <= 512,
                "bughunt-settings: saved models case-kept and capped");
        }
    }

    private static void TrailingDataIsCorrupt()
    {
        string path = Path.Combine(TempDir(), "settings.dat");
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            host.Settings.Privacy = PrivacyMode.LocalOnly;
            host.SaveExplicit();
        }
        byte[] blob = File.ReadAllBytes(path);
        var torn = new byte[blob.Length + 16];
        Buffer.BlockCopy(blob, 0, torn, 0, blob.Length);
        Buffer.BlockCopy(Encoding.UTF8.GetBytes("{\"extra\":true}  "),
            0, torn, blob.Length, 16);
        File.WriteAllBytes(path, torn);
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            _check(host.DiskStateCorrupt &&
                   host.Settings.Privacy == PrivacyMode.AskBeforeSending,
                "bughunt-settings: trailing data after root JSON is corrupt, fail-safe");
        }
    }

    private static void FutureSchemaRoutineSaveRefused()
    {
        string path = Path.Combine(TempDir(), "settings.dat");
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            host.Settings.SchemaVersion =
                SettingsManager.CurrentSchemaVersion + 1;
            host.Settings.UiLanguage = "fa";
            host.SaveExplicit();
            _check(host.LastSaveSucceeded,
                "bughunt-settings: explicit save writes future-schema file (setup)");
        }
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            host.Settings.UiLanguage = "en";
            host.Save();
            _check(!host.LastSaveSucceeded,
                "bughunt-settings: routine save refuses to overwrite newer schema");
            string onDisk = Encoding.UTF8.GetString(File.ReadAllBytes(path));
            _check(onDisk.Contains("\"fa\""),
                "bughunt-settings: newer-schema file untouched by routine save");
            host.SaveExplicit();
            _check(host.LastSaveSucceeded &&
                   Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("\"en\""),
                "bughunt-settings: explicit save is the deliberate overwrite path");
        }
    }

    private static void KnownSecretEvictionKeepsCurrentKey()
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            string current = "current-key-0123456789abcdef";
            LogRedactor.RegisterKnownSecret(current);
            for (int i = 0; i < LogRedactor.MaxKnownSecrets + 100; i++)
                LogRedactor.RegisterKnownSecret(
                    "rotated-key-" + i.ToString("D4") + "-0123456789");
            string newest = "rotated-key-" +
                (LogRedactor.MaxKnownSecrets + 99).ToString("D4") + "-0123456789";
            _check(!LogRedactor.Redact("paste " + newest + " end")
                    .Contains(newest),
                "bughunt-monitor: newest key still registered past the cap");
            // Re-registering (settings load/save does this) refreshes:
            // the in-use key must not age out under rotation pressure.
            LogRedactor.RegisterKnownSecret(current);
            for (int i = 0; i < LogRedactor.MaxKnownSecrets - 10; i++)
                LogRedactor.RegisterKnownSecret(
                    "second-wave-" + i.ToString("D4") + "-0123456789");
            _check(!LogRedactor.Redact("paste " + current + " end")
                    .Contains(current),
                "bughunt-monitor: re-registered current key survives eviction");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    private static void LogRotationStallTruncates()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "stall.log");
        File.WriteAllText(path, new string('x', (int)LogRedactor.MaxLogBytes + 1024));
        // Backup .1 cannot be replaced (a directory sits there): the old
        // chain stalled forever and the log grew without bound.
        Directory.CreateDirectory(path + ".1");
        _check(LogFileWriter.TryAppend(path, "fresh-line\n"),
            "bughunt-monitor: append succeeds despite blocked rotation backup");
        _check(new FileInfo(path).Length < 1024 * 1024,
            "bughunt-monitor: stalled rotation truncates, log stays bounded");
        _check(File.ReadAllText(path).Contains("fresh-line"),
            "bughunt-monitor: fresh line present after truncation");
    }

    private static void RedactBeforeCapStraddle()
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            string secret = "stra" + "ddle-key-0123456789abcdef0123456789";
            LogRedactor.RegisterKnownSecret(secret);
            string message = new string('a', Logger.MaxLogLineChars - 10) +
                secret + new string('b', 5000);
            string line = Logger.RedactCapped(message);
            _check(!line.Contains(secret.Substring(0, 20)),
                "bughunt-monitor: secret straddling log cap not leaked in clear");
            _check(line.Length <= Logger.MaxLogLineChars + 20,
                "bughunt-monitor: redacted log line still capped");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    private static void DocKeySanitizeCollisions()
    {
        _check(DocKeySanitizer.Sanitize("a/b") != DocKeySanitizer.Sanitize("a_b"),
            "bughunt-history: invalid-char key does not collide with underscore key");
        _check(DocKeySanitizer.Sanitize("x|sessions") !=
               DocKeySanitizer.Sanitize("x_sessions"),
            "bughunt-history: All-chats key does not collide with document key");
        _check(DocKeySanitizer.Sanitize("excel-0123abcd") == "excel-0123abcd",
            "bughunt-history: already-safe key unchanged (no orphaning)");
        _check(DocKeySanitizer.LegacySanitize("x|sessions") == "x_sessions",
            "bughunt-history: legacy mapping retained for migration/deletion");
        _check(DocKeySanitizer.Sanitize("doc.") != DocKeySanitizer.Sanitize("doc"),
            "bughunt-history: trailing-dot key does not collide");
    }

    private static void ChatStorageSourceContracts()
    {
        // ChatStorage itself is Windows/DPAPI-only and not compiled into
        // this harness; pin the delete-completeness wiring by source.
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string storage = dir == null ? "" : File.ReadAllText(Path.Combine(
            dir.FullName, "src", "OMNIX.Core", "Storage", "ChatStorage.cs"));
        _check(storage.Contains("ClearSessions(docKey);") &&
               storage.Contains("DeleteAllVariants"),
            "bughunt-history: deleting last chat clears side files like clear-all");
        _check(storage.Contains("SweepExpiredHistoryFiles") &&
               storage.Contains("HistoryMaxAgeDays"),
            "bughunt-history: expired history files swept even if never reopened");
        _check(storage.Contains("OldFileFor") &&
               storage.Contains("ExistingPath"),
            "bughunt-history: pre-fix history filenames migrated and deleted");
    }
}
