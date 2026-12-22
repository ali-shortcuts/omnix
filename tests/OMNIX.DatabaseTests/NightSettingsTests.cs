using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Cross-process settings sync: two SettingsManager instances on one file
// simulate two Office hosts (Excel + Word). A fake protector stands in for
// DPAPI (Windows-only); merge/watcher/mutex/corrupt logic under test is the
// exact production code.
internal static class NightSettingsTests
{
    private static Action<bool, string> _check;
    private static Action<object, object, string> _eq;

    private sealed class FakeProtector : ISettingsProtector
    {
        public bool FailUnprotect;
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++) result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (FailUnprotect || protectedBytes.Length == 0 || protectedBytes[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++) result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    private static string TempPath()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-settings-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "settings.dat");
    }

    private static SettingsManager Host(string path, bool watch = false, FakeProtector protector = null)
    {
        return new SettingsManager(path, watch, protector ?? new FakeProtector());
    }

    public static void Run(Action<bool, string> check, Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        MergePureTests();
        StaleHostSaveDoesNotClobber();
        ReloadPropagatesAndKeepsUnsavedEdits();
        DeletedKeyIsNotResurrected();
        CorruptExternalFileIsKeptAndRefused();
        CorruptInitialLoadRecoversOnExplicitSave();
        UnprotectableKeyIsPreserved();
        WatcherPropagates();
        ExternalDeletionResetsFailSafe();
        ConcurrentSavesMerge();
        LegacyPlaintextPurged();
        QueuedSaveCoalescesAndMerges();
        QueuedSaveNeverRevertsExplicitSave();
        QueuedSaveKeepsPostSnapshotEdit();
        BlackThemeMigration();
    }

    private static void BlackThemeMigration()
    {
        string path = TempPath();
        using (var host = Host(path))
        {
            host.Settings.SchemaVersion = 4;
            host.Settings.Theme = ThemeMode.System;
            host.Save();
        }
        using (var host = Host(path))
        {
            _eq(ThemeMode.Dark, host.Settings.Theme,
                "settings migration: existing System install becomes black/Dark");
            _eq(6, host.Settings.SchemaVersion,
                "settings migration: schema 6 persisted");
            host.Settings.Theme = ThemeMode.System;
            host.Save();
        }
        using (var host = Host(path))
            _eq(ThemeMode.System, host.Settings.Theme,
                "settings migration: schema-6 choice never overridden");
        string lightPath = TempPath();
        using (var host = Host(lightPath))
        {
            host.Settings.SchemaVersion = 4;
            host.Settings.Theme = ThemeMode.Light;
            host.Save();
        }
        using (var host = Host(lightPath))
            _eq(ThemeMode.Light, host.Settings.Theme,
                "settings migration: explicit Light preserved");
    }

    private static void MergePureTests()
    {
        var baseState = JObject.Parse(
            "{\"UiLanguage\":\"en\",\"Privacy\":1,\"AgentMode\":0," +
            "\"Models\":{\"groq\":\"a\",\"gemini\":\"b\"}}");
        var current = JObject.Parse(
            "{\"UiLanguage\":\"en\",\"Privacy\":1,\"AgentMode\":2," +
            "\"Models\":{\"groq\":\"a2\",\"gemini\":\"b\"}}");
        var remote = JObject.Parse(
            "{\"UiLanguage\":\"fa\",\"Privacy\":0,\"AgentMode\":1," +
            "\"Models\":{\"groq\":\"a\",\"gemini\":\"b2\"}}");
        JObject merged = SettingsMerge.MergeSettings(baseState, current, remote);
        _eq("fa", (string)merged["UiLanguage"], "settings merge: remote language adopted");
        _eq(0, (int)merged["Privacy"], "settings merge: remote LocalOnly adopted");
        // Both changed AgentMode (local Edit, remote Ask): restrictive wins.
        _eq(1, (int)merged["AgentMode"], "settings merge: AgentMode conflict -> Ask (restrictive)");
        _eq("a2", (string)merged["Models"]["groq"], "settings merge: local model kept");
        _eq("b2", (string)merged["Models"]["gemini"], "settings merge: remote model adopted");

        var privacyLocal = JObject.Parse("{\"Privacy\":1}");
        var privacyRemote = JObject.Parse("{\"Privacy\":0}");
        var privacyBase = JObject.Parse("{\"Privacy\":2}");
        _eq(0, (int)SettingsMerge.MergeSettings(privacyBase, privacyLocal, privacyRemote)["Privacy"],
            "settings merge: Privacy conflict -> LocalOnly (restrictive)");

        var keys = SettingsMerge.MergeKeys(
            new Dictionary<string, string> { { "groq", "old" }, { "gemini", "g" } },
            new Dictionary<string, string> { { "gemini", "g" }, { "mistral", "m" } },
            new Dictionary<string, string> { { "groq", "rotated" }, { "gemini", "g2" } });
        _check(!keys.ContainsKey("groq"), "settings merge keys: local delete beats remote rotation");
        _eq("g2", keys["gemini"], "settings merge keys: remote rotation adopted");
        _eq("m", keys["mistral"], "settings merge keys: local addition kept");
    }

    private static void StaleHostSaveDoesNotClobber()
    {
        string path = TempPath();
        using (var excel = Host(path))
        using (var word = Host(path))
        {
            excel.Settings.UiLanguage = "fa";
            excel.Settings.SelectedProviderId = "groq";
            excel.Settings.Privacy = PrivacyMode.LocalOnly;
            excel.Settings.AgentMode = AgentMode.Ask;
            excel.SetApiKey("groq", "sk-test-secret-1");
            _check(excel.LastSaveSucceeded, "settings xproc: excel save succeeds");
            _check(!File.ReadAllText(path).Contains("sk-test-secret-1"),
                "settings xproc: key never plaintext on disk");

            // Word is stale (loaded defaults); a routine speed toggle save
            // must not revert Excel's language/provider/privacy/mode/key.
            word.Settings.ExecutionStepDelayMs = 1200;
            word.Save();
            _check(word.LastSaveSucceeded, "settings xproc: stale word save succeeds");
            _eq("fa", word.Settings.UiLanguage, "settings xproc: stale save adopts language");
            _eq("groq", word.Settings.SelectedProviderId, "settings xproc: stale save adopts provider");
            _eq(PrivacyMode.LocalOnly, word.Settings.Privacy, "settings xproc: stale save adopts LocalOnly");
            _eq(AgentMode.Ask, word.Settings.AgentMode, "settings xproc: stale save adopts Ask mode");
            _eq("sk-test-secret-1", word.GetApiKey("groq"), "settings xproc: stale save adopts key");
            _eq(1200, word.Settings.ExecutionStepDelayMs, "settings xproc: local speed kept");

            using (var ppt = Host(path))
            {
                _eq("fa", ppt.Settings.UiLanguage, "settings xproc: third host sees language");
                _eq(1200, ppt.Settings.ExecutionStepDelayMs, "settings xproc: third host sees speed");
                _eq("sk-test-secret-1", ppt.GetApiKey("groq"), "settings xproc: third host sees key");
            }
        }
    }

    private static void ReloadPropagatesAndKeepsUnsavedEdits()
    {
        string path = TempPath();
        using (var excel = Host(path))
        using (var word = Host(path))
        {
            excel.Save();
            word.ReloadIfChanged();
            var events = new List<SettingsChangedEventArgs>();
            word.SettingsChanged += (sender, e) => events.Add(e);

            word.Settings.BusinessLocale = "unsaved local edit";
            excel.Settings.UiLanguage = "fa";
            excel.Settings.SelectedProviderId = "mistral";
            excel.Save();

            _check(word.ReloadIfChanged(), "settings reload: remote change applied");
            _eq("fa", word.Settings.UiLanguage, "settings reload: language propagated");
            _eq("mistral", word.Settings.SelectedProviderId, "settings reload: provider propagated");
            _eq("unsaved local edit", word.Settings.BusinessLocale,
                "settings reload: unsaved local edit preserved");
            _check(events.Count == 1 && events[0].Source == SettingsChangeSource.RemoteReload &&
                   events[0].HasField("UiLanguage"),
                "settings reload: event raised with field names");
            _check(!word.ReloadIfChanged(), "settings reload: second reload is a no-op");

            word.Save();
            using (var fresh = Host(path))
            {
                _eq("unsaved local edit", fresh.Settings.BusinessLocale,
                    "settings reload: preserved edit persists on save");
                _eq("fa", fresh.Settings.UiLanguage, "settings reload: language persists");
            }
        }
    }

    private static void DeletedKeyIsNotResurrected()
    {
        string path = TempPath();
        using (var excel = Host(path))
        {
            excel.SetApiKey("groq", "sk-to-delete");
            using (var word = Host(path))
            {
                _eq("sk-to-delete", word.GetApiKey("groq"), "settings keys: word loaded key");
                excel.SetApiKey("groq", null);
                word.Settings.ExecutionStepDelayMs = 100;
                word.Save(); // stale routine save
                _check(word.GetApiKey("groq") == null,
                    "settings keys: stale save does not resurrect deleted key");
            }
            using (var fresh = Host(path))
                _check(fresh.GetApiKey("groq") == null, "settings keys: deletion persisted");
        }
    }

    private static void CorruptExternalFileIsKeptAndRefused()
    {
        string path = TempPath();
        using (var word = Host(path))
        {
            word.Settings.UiLanguage = "fa";
            word.Settings.Privacy = PrivacyMode.LocalOnly;
            word.Save();
            _check(word.LastSaveSucceeded, "settings corrupt: initial save ok");

            File.WriteAllText(path, "garbage-not-omnix");
            _check(!word.ReloadIfChanged(), "settings corrupt: reload refuses corrupt file");
            _eq("fa", word.Settings.UiLanguage, "settings corrupt: last good language kept");
            _eq(PrivacyMode.LocalOnly, word.Settings.Privacy, "settings corrupt: last good privacy kept");
            _check(word.DiskStateCorrupt, "settings corrupt: corrupt flag exposed");

            word.Settings.ExecutionStepDelayMs = 100;
            word.Save();
            _check(!word.LastSaveSucceeded, "settings corrupt: routine save refused");
            _eq("garbage-not-omnix", File.ReadAllText(path),
                "settings corrupt: routine save does not overwrite corrupt file");

            word.SaveExplicit();
            _check(word.LastSaveSucceeded, "settings corrupt: explicit save recovers");
            using (var fresh = Host(path))
            {
                _eq("fa", fresh.Settings.UiLanguage, "settings corrupt: recovered language");
                _eq(PrivacyMode.LocalOnly, fresh.Settings.Privacy, "settings corrupt: recovered privacy");
            }
        }
    }

    private static void CorruptInitialLoadRecoversOnExplicitSave()
    {
        string path = TempPath();
        File.WriteAllText(path, "OMNIXS01{not json");
        using (var host = Host(path))
        {
            _eq(PrivacyMode.AskBeforeSending, host.Settings.Privacy,
                "settings corrupt-load: fails safe to AskBeforeSending");
            host.Settings.UiLanguage = "fa";
            host.SaveExplicit();
            _check(host.LastSaveSucceeded, "settings corrupt-load: explicit save recovers");
        }
        using (var fresh = Host(path))
            _eq("fa", fresh.Settings.UiLanguage, "settings corrupt-load: recovered file readable");
    }

    private static void UnprotectableKeyIsPreserved()
    {
        string path = TempPath();
        using (var excel = Host(path))
            excel.SetApiKey("groq", "sk-preserved");

        var failing = new FakeProtector { FailUnprotect = true };
        using (var word = Host(path, false, failing))
        {
            _check(word.GetApiKey("groq") == null,
                "settings dpapi: unprotectable key unavailable this session");
            word.Settings.ExecutionStepDelayMs = 100;
            word.Save();
            _check(word.LastSaveSucceeded, "settings dpapi: save with preserved key succeeds");
        }
        using (var fresh = Host(path))
            _eq("sk-preserved", fresh.GetApiKey("groq"),
                "settings dpapi: ciphertext preserved through other host save");
    }

    private static void WatcherPropagates()
    {
        string path = TempPath();
        using (var excel = Host(path))
        {
            excel.Save();
            using (var word = Host(path, watch: true))
            {
                var received = new ManualResetEventSlim(false);
                word.SettingsChanged += (sender, e) =>
                {
                    if (e.Source == SettingsChangeSource.RemoteReload) received.Set();
                };
                excel.Settings.UiLanguage = "fa";
                excel.Settings.AgentMode = AgentMode.Edit;
                excel.Save();
                _check(received.Wait(8000), "settings watcher: remote event within 8s");
                _eq("fa", word.Settings.UiLanguage, "settings watcher: language propagated live");
                _eq(AgentMode.Edit, word.Settings.AgentMode, "settings watcher: mode propagated live");
            }
        }
    }

    private static void ExternalDeletionResetsFailSafe()
    {
        string path = TempPath();
        using (var word = Host(path))
        {
            word.Settings.UiLanguage = "fa";
            word.Settings.Privacy = PrivacyMode.LocalOnly;
            word.SetApiKey("groq", "sk-wiped");
            File.Delete(path);
            word.Settings.BusinessLocale = "unsaved local edit";
            _check(!word.ReloadIfChanged(), "settings delete: first missing reload debounced");
            _check(word.ReloadIfChanged(), "settings delete: persistent deletion applied");
            _eq(PrivacyMode.AskBeforeSending, word.Settings.Privacy,
                "settings delete: privacy resets fail-safe, not CloudAllowed");
            _eq("en", word.Settings.UiLanguage, "settings delete: language reset");
            _check(word.GetApiKey("groq") == null, "settings delete: keys wiped");
            _eq("unsaved local edit", word.Settings.BusinessLocale,
                "settings delete: unsaved local edit kept");
        }
    }

    private static void ConcurrentSavesMerge()
    {
        string path = TempPath();
        using (var excel = Host(path))
        using (var word = Host(path))
        {
            excel.Save();
            word.ReloadIfChanged();
            var tasks = new[]
            {
                Task.Run(() =>
                {
                    for (int i = 0; i < 20; i++)
                    {
                        excel.Settings.ExecutionStepDelayMs = 100 + i;
                        excel.Save();
                    }
                }),
                Task.Run(() =>
                {
                    for (int i = 0; i < 20; i++)
                    {
                        word.Settings.HistoryMaxMessages = 500 + i;
                        word.Save();
                    }
                })
            };
            Task.WaitAll(tasks);
            using (var fresh = Host(path))
            {
                _check(fresh.Settings.ExecutionStepDelayMs >= 100 &&
                       fresh.Settings.ExecutionStepDelayMs <= 119,
                    "settings concurrent: file valid, excel field present");
                _check(fresh.Settings.HistoryMaxMessages >= 500 &&
                       fresh.Settings.HistoryMaxMessages <= 519,
                    "settings concurrent: file valid, word field present");
            }
        }
    }

    private static void LegacyPlaintextPurged()
    {
        string path = TempPath();
        var settings = OmnixSettings.CreateDefaults();
        string json = "{\"settings\":" + JsonConvert.SerializeObject(settings) +
            ",\"apiKeys\":{\"groq\":\"sk-legacy-plain\"}}";
        File.WriteAllBytes(path,
            Concat(Encoding.ASCII.GetBytes("OMNIXS01"), Encoding.UTF8.GetBytes(json)));
        using (var host = Host(path))
        {
            _eq("sk-legacy-plain", host.GetApiKey("groq"),
                "settings legacy: plaintext key lifted");
            _check(!File.ReadAllText(path).Contains("sk-legacy-plain"),
                "settings legacy: plaintext purged from disk on load");
        }
    }

    private static void QueuedSaveCoalescesAndMerges()
    {
        string path = TempPath();
        using (var excel = Host(path))
        using (var word = Host(path))
        {
            excel.Save();
            word.ReloadIfChanged();
            // Burst of routine toggles coalesces into one queued write.
            excel.Settings.UiLanguage = "fa";
            excel.QueueSave();
            excel.Settings.ExecutionStepDelayMs = 123;
            excel.QueueSave();
            _check(excel.HasPendingQueuedSave, "settings queue: pending before flush");
            // Another host saves a different field meanwhile: merge keeps both.
            word.Settings.HistoryMaxMessages = 777;
            word.Save();
            excel.FlushPendingSave();
            _check(!excel.HasPendingQueuedSave, "settings queue: flushed");
            using (var fresh = Host(path))
            {
                _eq("fa", fresh.Settings.UiLanguage, "settings queue: coalesced language persisted");
                _eq(123, fresh.Settings.ExecutionStepDelayMs, "settings queue: coalesced delay persisted");
                _eq(777, fresh.Settings.HistoryMaxMessages, "settings queue: remote field merged, not clobbered");
            }
            // Debounce timer persists without an explicit flush.
            excel.Settings.UiLanguage = "en";
            excel.QueueSave();
            bool landed = false;
            for (int i = 0; i < 50 && !landed; i++)
            {
                Thread.Sleep(100);
                using (var fresh = Host(path))
                    landed = fresh.Settings.UiLanguage == "en";
            }
            _check(landed, "settings queue: debounce timer persists in background");
        }
    }

    private static void QueuedSaveNeverRevertsExplicitSave()
    {
        string path = TempPath();
        using (var host = Host(path))
        {
            host.Settings.UiLanguage = "fa";
            host.QueueSave();               // stale snapshot queued
            host.Settings.UiLanguage = "en";
            host.SaveExplicit();            // newer explicit save supersedes
            host.FlushPendingSave();        // must be a no-op now
            using (var fresh = Host(path))
                _eq("en", fresh.Settings.UiLanguage,
                    "settings queue: stale snapshot cannot revert explicit save");
        }
    }

    private static void QueuedSaveKeepsPostSnapshotEdit()
    {
        string path = TempPath();
        using (var host = Host(path))
        {
            host.Save();
            host.Settings.UiLanguage = "fa";
            host.QueueSave();
            // Unsaved edit after the snapshot: flush must not revert it live.
            host.Settings.ExecutionStepDelayMs = 999;
            host.FlushPendingSave();
            _eq(999, host.Settings.ExecutionStepDelayMs,
                "settings queue: post-snapshot live edit kept");
            _eq("fa", host.Settings.UiLanguage, "settings queue: queued field applied live");
            using (var fresh = Host(path))
                _eq("fa", fresh.Settings.UiLanguage, "settings queue: queued field on disk");
        }
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var result = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, result, 0, a.Length);
        Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
        return result;
    }
}
