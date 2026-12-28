using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

// Provider/agent/settings particle hunt (net1037, 2026-12-24 10:37):
// 09:37 backlog of 9 + monitor handoff (UnregisterKnownSecret).
// Mocked/source shapes only; no live provider, no real Windows.
// Integrated into final-net (shard 185) as a union: items 2/3/5/9
// were already closed there in a different (kept) form, so those
// source-shape checks assert the final-net equivalents; the rest
// port as authored.
public static class BughuntNet1037Tests
{
    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var r = new byte[plain.Length + 1];
            r[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++)
                r[i + 1] = (byte)(plain[i] ^ 0x5A);
            return r;
        }
        public byte[] Unprotect(byte[] b)
        {
            if (b.Length == 0 || b[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var r = new byte[b.Length - 1];
            for (int i = 0; i < r.Length; i++) r[i] = (byte)(b[i + 1] ^ 0x5A);
            return r;
        }
    }

    private static string ReadSource(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string candidate = cwd;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            cwd = Path.GetDirectoryName(cwd);
        }
        return "";
    }

    private static int CountOf(string text, string needle)
    {
        int n = 0, at = 0;
        while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        { n++; at += needle.Length; }
        return n;
    }

    private static string TempPath()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net1037-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "settings.dat");
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. First-token watchdog must not kill a retry sitting in
        //    backoff: attempt 1 fails slow, Retry-After wait runs past
        //    the old attempt's 90s deadline, watchdog cancelled the
        //    round before attempt 2 ever started.
        {
            var progress = new StreamProgress();
            progress.BeginBackoff(60000);
            bool inBackoff = progress.InBackoff;
            progress.BeginAttempt();
            check(inBackoff && !progress.InBackoff,
                "net1037: backoff state set on retry, cleared at attempt start");
            string gateway = ReadSource("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            check(gateway.Contains("progress.BeginBackoff(delayMs)") &&
                  gateway.Contains("!progress.InBackoff"),
                "net1037: gateway watchdog exempts retry backoff");
        }

        // 2. Manual Ask->Plan loosening mid-request was half-done.
        //    Union form (final-net backlog): the selector is never
        //    locked and the loosening is persisted for the next
        //    request, while the running request stays pinned to its
        //    snapshot (EffectiveMode/MoreRestrictive) and any
        //    model-proposed pending loosening is superseded.
        {
            string chat = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "ChatView.xaml.cs");
            check(chat.Contains("No busy return") &&
                  chat.Contains("IsEnabled = true") &&
                  chat.Contains("settings.PendingAgentMode = null") &&
                  chat.Contains("settings.AgentMode = mode"),
                "net1037: manual loosening persisted, running request pinned");
        }

        // 3. Terminal activity line reused the stale operation label
        //    (duplicate old line as the terminal line).
        {
            string chat = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "ChatView.xaml.cs");
            // Union form: terminal phase itself is the line.
            check(chat.Contains("IsTerminalExecutionPhase(phase)") &&
                  chat.Contains("string.IsNullOrEmpty(operation)"),
                "net1037: terminal phase with no operation drops stale label");
        }

        // 4. confirmation_wait reported only for build_database; the
        //    ordinary-write and settings-write confirmations waited
        //    invisibly in the phase tracker.
        {
            string exec = ReadSource("src", "OMNIX.Core", "Tools",
                "ToolExecutor.cs");
            check(CountOf(exec, "ReportRequestPhase(\"confirmation_wait\"") >= 3,
                "net1037: confirmation_wait reported at all 3 confirmation sites");
        }

        // 5. HIGH: untouched empty key box wiped a preserved
        //    (undecryptable) key forever on LostFocus/Save.
        {
            string view = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "SettingsView.xaml.cs");
            // Union form (stricter): only a deliberate
            // typed-then-cleared sequence clears it.
            check(view.Contains("_apiKeySawNonEmptyEdit") &&
                  view.Contains("key.Length == 0 && _apiKeySawNonEmptyEdit"),
                "net1037: preserved key cleared only after deliberate edit");
        }

        // 6. SettingsChanged TOCTOU: events raised outside the gate
        //    could invert order vs the state they describe. Ordered
        //    queue + single drainer; reentrant handler save must not
        //    deadlock or lose/reorder events.
        {
            string mgr = ReadSource("src", "OMNIX.Core", "Settings",
                "SettingsManager.cs");
            check(mgr.Contains("_pendingEvents") &&
                  mgr.Contains("DrainSettingsEvents"),
                "net1037: settings events raised in state order via queue");
            string path = TempPath();
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            using (var other = new SettingsManager(path, false, new FakeProtector()))
            {
                var seen = new List<string>();
                host.SettingsChanged += (s2, e) =>
                {
                    seen.Add(string.Join(",", e.ChangedFields));
                    host.ReloadIfChanged(); // reentrant: no deadlock
                };
                other.Settings.Theme = ThemeMode.Light;
                other.Save();
                host.ReloadIfChanged();
                other.Settings.UiLanguage = "fa";
                other.Save();
                host.ReloadIfChanged();
                check(seen.Count >= 2 &&
                      seen[0].Contains("Theme") &&
                      seen[1].Contains("UiLanguage"),
                    "net1037: settings events keep order, reentrant handler safe");
            }
        }

        // 7. Corrupt-file recovery blocked when a key was entered:
        //    SetApiKey used a routine save, refused on corrupt disk,
        //    and the Save flow aborted before SaveExplicit recovery.
        {
            string path = TempPath();
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes("garbage-not-omnix"));
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                check(host.DiskStateCorrupt,
                    "net1037: corrupt settings detected at load");
                host.SetApiKey("groq", "gsk-recovery-key-1234567890");
                check(host.LastSaveSucceeded && !host.DiskStateCorrupt,
                    "net1037: entering a key recovers corrupt settings file");
            }
            using (var host = new SettingsManager(path, false, new FakeProtector()))
                check(host.GetApiKey("groq") == "gsk-recovery-key-1234567890",
                    "net1037: recovered key survives restart");
        }

        // 8. Queued save lost on cross-process mutex timeout: pending
        //    snapshot was cleared before the save attempt and never
        //    retried. It must stay queued and land after release.
        {
            string path = TempPath();
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                host.Save();
                string name;
                using (var sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(
                        Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
                    var sb = new StringBuilder();
                    foreach (byte b in hash) sb.Append(b.ToString("x2"));
                    name = "Local\\OMNIX.Settings." + sb.ToString().Substring(0, 16);
                }
                var held = new ManualResetEventSlim(false);
                var release = new ManualResetEventSlim(false);
                var holder = new Thread(() =>
                {
                    using (var mutex = new Mutex(false, name))
                    {
                        mutex.WaitOne();
                        held.Set();
                        release.Wait(30000);
                        mutex.ReleaseMutex();
                    }
                });
                holder.IsBackground = true;
                holder.Start();
                held.Wait(10000);
                host.Settings.UiLanguage = "fa";
                host.QueueSave();
                host.FlushPendingSave(); // 3s mutex timeout inside
                bool stillQueued = host.HasPendingQueuedSave;
                release.Set();
                holder.Join(10000);
                bool landed = false;
                for (int i = 0; i < 40 && !landed; i++)
                {
                    Thread.Sleep(250);
                    landed = !host.HasPendingQueuedSave &&
                             host.LastSaveSucceeded;
                }
                check(stillQueued && landed,
                    "net1037: queued save survives mutex timeout and lands later");
            }
        }

        // 9. Model-test results rebuilt the whole list per result
        //    (quadratic UI work). Coalesce renders.
        {
            string view = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "SettingsView.xaml.cs");
            // Union form: 250ms DispatcherTimer coalescing.
            check(view.Contains("ScheduleRenderModelList") &&
                  view.Contains("_renderModelListTimer"),
                "net1037: per-result model list renders coalesced");
        }

        // 10. Monitor handoff: removed/rotated keys must leave the
        //     known-secret registry (bounded registry must not keep
        //     redacting — or counting — dead keys forever).
        {
            string oldKey = "zzqxwkjvbnm1037oldkey9876";
            string newKey = "zzqxwkjvbnm1037newkey5432";
            LogRedactor.RegisterKnownSecret(oldKey);
            bool redactedBefore = !LogRedactor.Redact("x " + oldKey + " y")
                .Contains(oldKey);
            LogRedactor.UnregisterKnownSecret(oldKey);
            bool clearAfter = LogRedactor.Redact("x " + oldKey + " y")
                .Contains(oldKey);
            check(redactedBefore && clearAfter,
                "net1037: UnregisterKnownSecret removes raw+encoded forms");

            string path = TempPath();
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                host.SetApiKey("groq", oldKey);
                host.SetApiKey("groq", newKey);
                check(LogRedactor.Redact(oldKey).Contains(oldKey) &&
                      !LogRedactor.Redact(newKey).Contains(newKey),
                    "net1037: key rotation unregisters old, registers new");
                host.SetApiKey("groq", null);
                check(LogRedactor.Redact(newKey).Contains(newKey),
                    "net1037: key removal unregisters secret");
            }
        }
    }
}
