using System;
using System.IO;
using OMNIX.Core.Settings;
using OMNIX.Core.Ui;

// Task pane width lane (v0.1): responsive 560 DIP default, host/DPI-aware
// clamping, and remembered user width. The pure policy
// (OMNIX.Core.Ui.TaskPaneWidth) and the settings persistence path are the
// exact production code; the three VSTO hosts cannot execute on Linux, so
// their wiring is pinned structurally like OldHostsAuditTests. Real
// Office resize behaviour stays a real-machine gate.
internal static class PaneWidthTests
{
    private static Action<bool, string> _check;
    private static Action<object, object, string> _eq;

    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++) result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes.Length == 0 || protectedBytes[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++) result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    public static void Run(Action<bool, string> check, Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        DefaultWidthTests();
        ClampingTests();
        DpiTests();
        PersistDecisionTests();
        SettingsPersistenceTests();
        HostWiringTests();
    }

    private static void DefaultWidthTests()
    {
        _eq(560, TaskPaneWidth.DefaultWidthDip, "pane width: default is 560 DIP");
        _check(TaskPaneWidth.DefaultWidthDip > 360 + 150,
            "pane width: default much wider than old 360px");
        // Roomy hosts get the full default.
        _eq(560, TaskPaneWidth.ResolveInitialWidthPx(0, 1920, 1.0),
            "pane width: default on 1920 host");
        _eq(560, TaskPaneWidth.ResolveInitialWidthPx(0, 1366, 1.0),
            "pane width: default on 1366 laptop");
        // Unknown host width: absolute bounds only.
        _eq(560, TaskPaneWidth.ResolveInitialWidthPx(0, 0, 1.0),
            "pane width: default when host width unknown");
        // Small / non-maximized host: first open capped at 45%.
        _eq(460, TaskPaneWidth.ResolveInitialWidthPx(0, 1024, 1.0),
            "pane width: default capped at 45% of 1024 host");
        _eq(360, TaskPaneWidth.ResolveInitialWidthPx(0, 800, 1.0),
            "pane width: default capped at 45% of 800 host");
        // Tiny host: minimum usable pane, but never covering the host.
        _eq(260, TaskPaneWidth.ResolveInitialWidthPx(0, 500, 1.0),
            "pane width: tiny host still gets minimum pane");
        _eq(220, TaskPaneWidth.ResolveInitialWidthPx(0, 300, 1.0),
            "pane width: pane never wider than host minus sliver");
        _check(TaskPaneWidth.ResolveInitialWidthPx(0, 300, 1.0) < 300,
            "pane width: document sliver remains on tiny host");
    }

    private static void ClampingTests()
    {
        // Saved user width honoured on a roomy host, beyond old 640 clamp.
        _eq(800, TaskPaneWidth.ResolveInitialWidthPx(800, 1920, 1.0),
            "pane width: saved 800 restored (old clamp was 640)");
        _eq(1000, TaskPaneWidth.ResolveInitialWidthPx(1000, 2560, 1.0),
            "pane width: saved max restored on wide host");
        // Saved width clamped to 70% of a smaller host, not lost.
        _eq(716, TaskPaneWidth.ResolveInitialWidthPx(800, 1024, 1.0),
            "pane width: saved 800 clamped to 70% of 1024 host");
        _eq(560, TaskPaneWidth.ResolveInitialWidthPx(800, 800, 1.0),
            "pane width: saved 800 clamped to 70% of 800 host");
        // Corrupt/hand-edited saved values.
        _eq(0, TaskPaneWidth.SanitizeSavedDip(0), "pane width: 0 means never resized");
        _eq(0, TaskPaneWidth.SanitizeSavedDip(-50), "pane width: negative saved -> unset");
        _eq(260, TaskPaneWidth.SanitizeSavedDip(50), "pane width: tiny saved floored");
        _eq(1000, TaskPaneWidth.SanitizeSavedDip(99999), "pane width: huge saved capped");
        _eq(560, TaskPaneWidth.ResolveInitialWidthPx(-1, 1920, 1.0),
            "pane width: corrupt saved falls back to default");
        // Live resize clamp: user may drag wide, never past 70%/max.
        _eq(900, TaskPaneWidth.ClampResizeWidthPx(900, 1920, 1.0),
            "pane width: drag to 900 allowed on 1920 host");
        _eq(1000, TaskPaneWidth.ClampResizeWidthPx(1400, 2560, 1.0),
            "pane width: drag clamped at 1000 DIP max");
        _eq(716, TaskPaneWidth.ClampResizeWidthPx(900, 1024, 1.0),
            "pane width: drag clamped at 70% of 1024 host");
        _eq(300, TaskPaneWidth.ClampResizeWidthPx(300, 1920, 1.0),
            "pane width: drag narrower obeyed in-session");
        _eq(220, TaskPaneWidth.ClampResizeWidthPx(220, 1920, 1.0),
            "pane width: no lower clamp on live drag");
        _eq(0, TaskPaneWidth.ClampResizeWidthPx(0, 1920, 1.0),
            "pane width: zero width left alone (teardown)");
    }

    private static void DpiTests()
    {
        // 150% scaling: 560 DIP is 840 device px on a 2880px host.
        _eq(840, TaskPaneWidth.ResolveInitialWidthPx(0, 2880, 1.5),
            "pane width: default scales with DPI");
        // Same physical laptop at 150%: host is 1366 device px, so the
        // 45% cap applies in device pixels.
        _eq(614, TaskPaneWidth.ResolveInitialWidthPx(0, 1366, 1.5),
            "pane width: host cap applies in device pixels at 150%");
        _eq(800, TaskPaneWidth.PersistDipForPx(1200, 1.5),
            "pane width: persisted as DIP, not device px");
        _eq(1200, TaskPaneWidth.ResolveInitialWidthPx(800, 2880, 1.5),
            "pane width: saved DIP re-scales on high-DPI monitor");
        _eq(560, TaskPaneWidth.ResolveInitialWidthPx(0, 1920, 0),
            "pane width: unknown DPI falls back to 100%");
        _eq(560, TaskPaneWidth.ResolveInitialWidthPx(0, 1920, double.NaN),
            "pane width: NaN DPI falls back to 100%");
        _eq(1.0, TaskPaneWidth.SanitizeDpiScale(-2), "pane width: negative DPI sanitized");
        _eq(4.0, TaskPaneWidth.SanitizeDpiScale(99), "pane width: absurd DPI clamped");
    }

    private static void PersistDecisionTests()
    {
        // Baseline = applied default: no drag, nothing persisted, so the
        // responsive default keeps applying on other screens.
        _check(!TaskPaneWidth.ShouldPersist(560, 1.0, 560),
            "pane width: untouched default not persisted");
        _check(!TaskPaneWidth.ShouldPersist(563, 1.0, 560),
            "pane width: layout jitter not persisted");
        _check(TaskPaneWidth.ShouldPersist(700, 1.0, 560),
            "pane width: user drag wider persisted");
        _check(TaskPaneWidth.ShouldPersist(420, 1.0, 560),
            "pane width: user drag narrower persisted");
        // Baseline = clamped restore (saved 800 on 1024 host -> 716):
        // opening there must not overwrite the saved 800.
        _check(!TaskPaneWidth.ShouldPersist(716, 1.0, 716),
            "pane width: clamped restore not persisted over saved width");
        _eq(260, TaskPaneWidth.PersistDipForPx(200, 1.0),
            "pane width: persisted width floored at minimum");
        _eq(1000, TaskPaneWidth.PersistDipForPx(5000, 1.0),
            "pane width: persisted width capped at maximum");
    }

    private static void SettingsPersistenceTests()
    {
        // Defaults / old settings files: unset width, wider default.
        _eq(0, OmnixSettings.CreateDefaults().TaskPaneWidthDip,
            "pane width: defaults leave width unset");
        var legacy = new OmnixSettings();
        _check(!legacy.ClampLimits() || legacy.TaskPaneWidthDip == 0,
            "pane width: legacy settings keep unset width");
        var corrupt = OmnixSettings.CreateDefaults();
        corrupt.TaskPaneWidthDip = 99999;
        _check(corrupt.ClampLimits() && corrupt.TaskPaneWidthDip == 1000,
            "pane width: ClampLimits caps corrupt width");
        corrupt.TaskPaneWidthDip = -5;
        corrupt.ClampLimits();
        _eq(0, corrupt.TaskPaneWidthDip, "pane width: ClampLimits clears negative width");

        // Cross-process: a resize saved by one host is seen by the next
        // host/session, and a stale host's routine save must not revert
        // it (existing settings merge behaviour preserved).
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-pane-width-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.dat");
        using (var excel = new SettingsManager(path, false, new FakeProtector()))
        using (var word = new SettingsManager(path, false, new FakeProtector()))
        {
            _eq(0, excel.Settings.TaskPaneWidthDip, "pane width: fresh install unset");
            excel.Settings.TaskPaneWidthDip = 760;
            excel.QueueSave();
            excel.FlushPendingSave();
            _check(excel.LastSaveSucceeded, "pane width: queued resize save succeeds");

            word.Settings.ExecutionStepDelayMs = 1200; // stale routine save
            word.Save();
            _eq(760, word.Settings.TaskPaneWidthDip,
                "pane width: stale host save adopts, never reverts, width");
            _eq(1200, word.Settings.ExecutionStepDelayMs,
                "pane width: stale host local edit kept alongside width");

            using (var ppt = new SettingsManager(path, false, new FakeProtector()))
                _eq(760, ppt.Settings.TaskPaneWidthDip,
                    "pane width: third host/session restores saved width");
        }
    }

    private static void HostWiringTests()
    {
        string root = RepoRoot();
        _check(root != null, "pane width: repo root located");
        if (root == null) return;
        string[] paneFiles =
        {
            "src/OMNIX.Excel/ExcelTaskPaneService.cs",
            "src/OMNIX.Word/WordTaskPaneService.cs",
            "src/OMNIX.PowerPoint/PowerPointTaskPaneService.cs"
        };
        foreach (string relative in paneFiles)
        {
            string tag = "pane width " + Path.GetFileName(relative) + ": ";
            string text = Read(root, relative);
            _check(text.Contains("TaskPaneWidthHost.InitialWidthPx(hostControl, (IntPtr)key)"),
                tag + "initial width from shared policy");
            _check(text.Contains("TaskPaneWidthHost.TrackResize(hostControl, (IntPtr)key,"),
                tag + "resize tracking attached");
            _check(!text.Contains("DefaultWidth = 360") && !text.Contains("MaxWidth = 640"),
                tag + "old fixed 360/640 widths gone");
        }
        string core = Read(root, "src/OMNIX.Core/OMNIX.Core.csproj");
        _check(core.Contains("Ui\\TaskPaneWidth.cs") && core.Contains("Ui\\TaskPaneWidthHost.cs"),
            "pane width: shared files in Core project");
        string glue = Read(root, "src/OMNIX.Core/Ui/TaskPaneWidthHost.cs");
        _check(glue.Contains("GetDpiForWindow") && glue.Contains("GetWindowRect") &&
               glue.Contains("QueueSave()"),
            "pane width: glue measures host/DPI and persists via QueueSave");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src", "OMNIX.Excel")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }
}
