using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

// Startup/memory lane (v0.2): deterministic proxies, not wall-clock claims.
//  - Info lifecycle milestones coalesce into ONE bug-document rewrite
//    (before: one full read/parse/trim/write per milestone, on the Office
//    UI thread, each able to wait 750 ms on another host's mutex).
//  - Warning/error/fatal stay synchronous and carry deferred info first.
//  - The byte-cap trim no longer serializes the whole document when a
//    conservative size estimate already fits.
//  - Trigger matching caches normalized/regex forms (bounded).
//  - Source contracts pin the lazy/eager decisions that only real Office
//    can execute: no unused shared gateway + local probe at host startup,
//    skill-pack prewarm off the UI thread, Settings/About pages built on
//    first show, in-memory chat history bounded.
internal static class LaneStartupTests
{
    private static Action<bool, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name)
    {
        _check(condition, name);
    }

    public static void Run(Action<bool, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        CoalescedLifecycle();
        ErrorCarriesDeferredInfo();
        DeferredCapBounded();
        TriggerCacheBoundedAndCorrect();
        SettingsDateLikeStringSurvivesSingleParse();
        CorruptKeyFloodLogsOnce();
        SourceContracts();
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-startup-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CoalescedLifecycle()
    {
        string dir = TempDir();
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            for (int i = 0; i < 10; i++)
                Check(BugMonitor.RecordLifecycle("startup",
                    "startup milestone " + i, "Excel", "16.0"),
                    "startup: lifecycle milestone " + i + " recorded");
            _eq(10, BugMonitor.DeferredInfoCount,
                "startup: 10 info milestones deferred, none written yet");
            _eq(0L, BugMonitor.DocumentWriteCount,
                "startup: zero document rewrites during milestone burst");
            Check(!File.Exists(BugMonitor.BugFilePath),
                "startup: bug file not rewritten per milestone");
            Check(BugMonitor.FlushPending(), "startup: flush lands coalesced batch");
            _eq(1L, BugMonitor.DocumentWriteCount,
                "startup: 10 milestones = exactly 1 document rewrite");
            _eq(0, BugMonitor.DeferredInfoCount, "startup: deferred queue drained");
            string text = File.ReadAllText(BugMonitor.BugFilePath);
            int first = text.IndexOf("startup milestone 0", StringComparison.Ordinal);
            int last = text.IndexOf("startup milestone 9", StringComparison.Ordinal);
            Check(first >= 0 && last > first,
                "startup: coalesced milestones persisted in order");
            _eq(0L, BugMonitor.TrimSerializationCount,
                "startup: small document trim skips whole-document serialize");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void ErrorCarriesDeferredInfo()
    {
        string dir = TempDir();
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            BugMonitor.RecordLifecycle("startup", "pane created marker", "Word", "16.0");
            BugMonitor.RecordLifecycle("startup", "ribbon loaded marker", "Word", "16.0");
            Check(BugMonitor.RecordError("ui", "pane boom marker",
                new InvalidOperationException("boom"), "Word", "16.0"),
                "startup: error recorded synchronously");
            _eq(1L, BugMonitor.DocumentWriteCount,
                "startup: error + deferred info = 1 rewrite, not 3");
            _eq(0, BugMonitor.DeferredInfoCount,
                "startup: error flushes deferred info ahead of itself");
            // Order inside the events array (the summary block above it
            // legitimately names the last failure first).
            var docEvents = (JArray)JObject.Parse(
                File.ReadAllText(BugMonitor.BugFilePath))["events"];
            int info = -1, error = -1;
            for (int i = 0; i < docEvents.Count; i++)
            {
                string message = (string)docEvents[i]["message"] ?? "";
                if (info < 0 && message.Contains("pane created marker")) info = i;
                if (error < 0 && message.Contains("pane boom marker")) error = i;
            }
            Check(info >= 0 && error > info,
                "startup: deferred info precedes the error in the document");
            // Warning is synchronous too (self-check hints, slow ops).
            BugMonitor.RecordEvent("warning", "tool", "tool_execute_end",
                "warning marker", null, "Word", "16.0", null, true);
            _eq(2L, BugMonitor.DocumentWriteCount,
                "startup: warning persists immediately");
            Check(File.ReadAllText(BugMonitor.BugFilePath).Contains("warning marker"),
                "startup: warning on disk before return");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void DeferredCapBounded()
    {
        string dir = TempDir();
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            for (int i = 0; i < 1200; i++)
                BugMonitor.RecordLifecycle("startup", "flood " + i, "Excel", "16.0");
            Check(BugMonitor.DeferredInfoCount <= 1024,
                "startup: deferred info queue bounded at 1024");
            Check(BugMonitor.DroppedDeferredInfoCount >= 176,
                "startup: dropped deferred milestones counted, not silent");
            Check(BugMonitor.FlushPending(), "startup: flood flush succeeds");
            _eq(1L, BugMonitor.DocumentWriteCount,
                "startup: 1200-milestone flood = 1 rewrite");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TriggerCacheBoundedAndCorrect()
    {
        string request = SkillSelector.NormalizeText("Build TABLES and a صورت‌جلسه");
        Check(SkillSelector.TriggerMatches("table", request),
            "startup: cached ASCII trigger keeps plural/boundary match");
        Check(!SkillSelector.TriggerMatches("tab", request),
            "startup: cached ASCII trigger keeps word-boundary rejection");
        Check(SkillSelector.TriggerMatches("صورت جلسه", request),
            "startup: cached Persian trigger keeps ZWNJ-insensitive match");
        int before = SkillSelector.CachedTriggerCount;
        SkillSelector.TriggerMatches("table", request);
        _eq(before, SkillSelector.CachedTriggerCount,
            "startup: repeat trigger reuses cached form");
        for (int i = 0; i < 600; i++)
            SkillSelector.TriggerMatches("unique-trigger-" + i, request);
        Check(SkillSelector.CachedTriggerCount <= 512,
            "startup: trigger cache bounded at 512");
    }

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

    private static void SettingsDateLikeStringSurvivesSingleParse()
    {
        // ReadDisk now parses the payload once (JObject) instead of twice;
        // a date-looking model id must stay a string, never become a
        // DateTime token that re-serializes differently.
        string dir = TempDir();
        string path = Path.Combine(dir, "settings.dat");
        try
        {
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                host.Settings.Models["custom"] = "2026-12-20";
                host.Save();
            }
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                _eq("2026-12-20", host.Settings.Models["custom"],
                    "startup: date-like model id survives single-parse load");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class FailingProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain) { return plain; }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            throw new InvalidOperationException("fake DPAPI failure");
        }
    }

    private static void CorruptKeyFloodLogsOnce()
    {
        // 600 undecryptable entries used to log (and synchronously rewrite
        // the bug document) per entry on the settings-load thread.
        string dir = TempDir();
        string logs = TempDir();
        try
        {
            BugMonitor.OverrideLogsDir = logs;
            var keys = new JObject();
            for (int i = 0; i < 600; i++) keys["provider" + i] = "AAAA";
            var dto = new JObject
            {
                ["settings"] = new JObject(),
                ["protectedKeys"] = keys
            };
            string path = Path.Combine(dir, "settings.dat");
            File.WriteAllText(path, "OMNIXS01" + dto.ToString());
            using (var manager = new SettingsManager(path, false, new FailingProtector()))
            {
                manager.SaveExplicit();
            }
            Check(BugMonitor.DocumentWriteCount <= 3,
                "startup: 600 undecryptable keys = aggregated log, not 600 rewrites (got " +
                BugMonitor.DocumentWriteCount + ")");
            string text = File.ReadAllText(BugMonitor.BugFilePath);
            Check(text.Contains("could not be unprotected"),
                "startup: aggregated key-failure evidence recorded");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
            try { Directory.Delete(logs, true); } catch { }
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static void SourceContracts()
    {
        string root = RepoRoot();
        Check(root != null, "startup: repo root located for contract tests");
        if (root == null) return;

        foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
        {
            string addIn = Read(root, "src/OMNIX." + host + "/ThisAddIn.cs");
            Check(!addIn.Contains("SharedGateway"),
                "startup: " + host + " builds no unused shared gateway");
            Check(!addIn.Contains("ProbeLocalAsync"),
                "startup: " + host + " fires no local probe before a pane exists");
            Check(addIn.Contains("Skills.Packs") && addIn.Contains("Task.Run"),
                "startup: " + host + " prewarms skill packs off the UI thread");
        }

        string workspaceXaml = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        Check(!workspaceXaml.Contains("<local:SettingsView") &&
              !workspaceXaml.Contains("<local:AboutView"),
            "startup: Settings/About BAML not constructed at pane creation");
        string workspace = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        Check(workspace.Contains("EnsureSettings()") &&
              workspace.Contains("EnsureAbout()"),
            "startup: Settings/About built on first show");
        string about = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        int ctor = about.IndexOf("public AboutView()", StringComparison.Ordinal);
        int onShown = about.IndexOf("public void OnShown()", StringComparison.Ordinal);
        Check(ctor >= 0 && onShown > ctor &&
              !about.Substring(ctor, onShown - ctor).Contains("LoadSystemCard();"),
            "startup: About system-card/learning loads deferred to first show");

        string controller = Read(root, "src/OMNIX.Core/Ui/WorkspaceController.cs");
        Check(controller.Contains("MaxRetainedImageBytes") &&
              controller.Contains("TrimTurnsLocked"),
            "startup: in-memory chat history + image bytes bounded");
        string chatView = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        Check(chatView.Contains("MaxAllTurns"),
            "startup: ChatView full-history list bounded");

        string settings = Read(root, "src/OMNIX.Core/Settings/SettingsManager.cs");
        Check(!settings.Contains("DeserializeObject<SettingsDto>"),
            "startup: settings payload parsed once per load");
    }
}
