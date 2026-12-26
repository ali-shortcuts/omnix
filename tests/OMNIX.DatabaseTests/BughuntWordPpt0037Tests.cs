using System;
using System.IO;
using OMNIX.Core.Ui;

// Lane C bug hunt (Word + PowerPoint hosts, 2026-12-23 00:37 run),
// extended to Excel (Ali's proven real host, which still had every
// one of these bugs) plus the ResetDefault tracker race in all three.
// The VSTO host projects cannot compile/run on Linux (COM + Office
// interop), so host fixes are pinned by source contract, exactly like
// PaneOpenTests; the width arithmetic itself is pure logic and is
// checked numerically against the real TaskPaneWidth.
internal static class BughuntWordPpt0037Tests
{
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

    private static bool Ordered(string text, string first, string second)
    {
        int a = text.IndexOf(first, StringComparison.Ordinal);
        int b = text.IndexOf(second, StringComparison.Ordinal);
        return a >= 0 && b > a;
    }

    public static void Run(Action<bool, string> check)
    {
        // --- pure-logic proof of the unit mix-up that was fixed ---
        // InitialWidthPx returns device pixels: the 420 DIP default at
        // 150% DPI is 630px, and a saved 600 DIP width is 600px at 100%.
        // The old host code capped that pixel value at 420 (the DIP
        // number), so both cases opened far narrower than intended.
        check(TaskPaneWidth.DipToPx(TaskPaneWidth.DefaultWidthDip, 1.5) == 630,
            "wordppt0037: 420 DIP at 150% DPI is 630px (old cap forced 420px)");
        check(TaskPaneWidth.ResolveInitialWidthPx(600, 4000, 1.0) == 600,
            "wordppt0037: saved 600 DIP resolves to 600px (old cap forced 420px)");
        check(TaskPaneWidth.ResolveInitialWidthPx(0, 4000, 1.5) == 630,
            "wordppt0037: default at 150% DPI resolves to 630px");
        // Reset resolves through the same path with saved=0, so a
        // narrow host window caps it at the 45% responsive fraction
        // instead of forcing the full 420 DIP over the document.
        check(TaskPaneWidth.ResolveInitialWidthPx(0, 800, 1.0) == 360,
            "wordppt0037: reset default on an 800px host is capped to 360px");
        // ResetDefault race, numerically: after the tracker baseline
        // is reset to the applied width, a late SizeChanged landing
        // on that same width is not a user choice (never persisted),
        // while a later real drag away from it still is.
        check(!TaskPaneWidth.ShouldPersist(630, 1.5,
                  TaskPaneWidth.PersistDipForPx(630, 1.5)),
            "wordppt0037: late SizeChanged at reset width does not persist");
        check(TaskPaneWidth.ShouldPersist(750, 1.5,
                  TaskPaneWidth.PersistDipForPx(630, 1.5)),
            "wordppt0037: user drag after reset still persists");

        string root = RepoRoot();
        check(root != null, "wordppt0037: repo root located");
        if (root == null) return;

        // Tracker re-baseline API the ResetDefault fix relies on:
        // a handle the host keeps per pane, a programmatic-width
        // marker that suppresses persist (including the clamp path)
        // until a far width arrives.
        string glue = Read(root, "src/OMNIX.Core/Ui/TaskPaneWidthHost.cs");
        check(glue.Contains("public static ResizeTracker TrackResize(") &&
              glue.Contains("public sealed class ResizeTracker") &&
              glue.Contains("public void ResetBaseline(int appliedWidthPx)") &&
              glue.Contains("_programmaticPx") &&
              glue.Contains("userGrewIntoCap && !programmatic"),
            "wordppt0037: tracker ResetBaseline suppresses programmatic persist");

        string[] hosts = { "Excel", "Word", "PowerPoint" };
        foreach (string h in hosts)
        {
            string svc = Read(root, "src/OMNIX." + h + "/" + h + "TaskPaneService.cs");
            string rib = Read(root, "src/OMNIX." + h + "/OmnixRibbon.cs");
            string addin = Read(root, "src/OMNIX." + h + "/ThisAddIn.cs");
            string p = "wordppt0037 " + h + ": ";

            check(svc.Contains("pane.Width = initialWidthPx;") &&
                  !svc.Contains("Math.Min(initialWidthPx, TaskPaneWidth.DefaultWidthDip)"),
                p + "initial width applied in px, no DIP cap on a px value");
            // Scope to the ResetDefault case: the tracker must be
            // re-baselined BEFORE the programmatic width is applied
            // (its SizeChanged may arrive late, after this handler
            // returns, and must not persist the reset width back as
            // a user choice), the width must come from InitialWidthPx
            // (host-clamped, DPI-scaled px, never raw DIP-as-pixels),
            // and the final clear must run in a finally so a throwing
            // Visible=true cannot skip it.
            int resetAt = svc.IndexOf("case PaneChromeAction.ResetDefault:",
                StringComparison.Ordinal);
            string reset = resetAt >= 0 ? svc.Substring(resetAt) : "";
            int floatAt = reset.IndexOf("case PaneChromeAction.Float:",
                StringComparison.Ordinal);
            if (floatAt >= 0) reset = reset.Substring(0, floatAt);
            int firstClear = reset.IndexOf("ClearSavedWidth();",
                StringComparison.Ordinal);
            int lastClear = reset.LastIndexOf("ClearSavedWidth();",
                StringComparison.Ordinal);
            check(svc.Contains("settings.Settings.TaskPaneWidthDip = 0;") &&
                  reset.Contains("int resetWidthPx = TaskPaneWidthHost.InitialWidthPx(") &&
                  reset.Contains("pane.Width = resetWidthPx;") &&
                  !svc.Contains("pane.Width = TaskPaneWidth.DefaultWidthDip;") &&
                  firstClear >= 0 && lastClear > firstClear &&
                  Ordered(reset, "ClearSavedWidth();",
                      "TaskPaneWidthHost.InitialWidthPx(") &&
                  Ordered(reset, "tracker.ResetBaseline(resetWidthPx);",
                      "pane.Width = resetWidthPx;") &&
                  Ordered(reset, "pane.Visible = true;", "finally") &&
                  reset.Contains("tracker.ResetBaseline(pane.Width);") &&
                  reset.LastIndexOf("pane.Visible = true;",
                      StringComparison.Ordinal) < lastClear,
                p + "ResetDefault re-baselines tracker, clears in finally");
            check(svc.Contains(
                      "_widthTrackers[key] = TaskPaneWidthHost.TrackResize(hostControl, (IntPtr)key,"),
                p + "resize tracker handle kept per pane for ResetDefault");
            // Dock persisted only after the COM set succeeds.
            check(Ordered(svc,
                      "pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionRight;",
                      "PersistDock(\"Right\");") &&
                  Ordered(svc,
                      "pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionLeft;",
                      "PersistDock(\"Left\");") &&
                  Ordered(svc,
                      "pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionFloating;",
                      "PersistDock(\"Floating\");"),
                p + "dock persisted after apply, not before");
            check(svc.Contains("if (ownerWindow == null && ActiveWindowKey() != key)"),
                p + "pane never bound to a different window than its key");
            // Scope to ReleaseWindow: CreatePane also removes panes
            // from the collection on its own failure paths.
            int releaseAt = svc.IndexOf("private void ReleaseWindow",
                StringComparison.Ordinal);
            string release = releaseAt >= 0 ? svc.Substring(releaseAt) : "";
            check(Ordered(release, "_panes.Remove(key);",
                      "_addIn.CustomTaskPanes.Remove(pane);") &&
                  release.Contains("_widthTrackers.Remove(key);"),
                p + "released pane removed from VSTO collection, not orphaned");
            check(svc.Contains("_startupTicks = 0;"),
                p + "re-attach gets a fresh startup-tick window");
            check(svc.Contains("new List<WorkspaceController>(_controllers.Values)") &&
                  svc.Contains("new List<CustomTaskPane>(_panes.Values)"),
                p + "DisposeAll iterates snapshots, re-entry cannot throw it");
            check(svc.Contains("pane.DockPosition != SavedDockPosition())\n                        {"),
                p + "dock re-assert on show is braced to the mismatch case");
            // The pre-show re-assert must be mismatch-only too: the
            // old unconditional one-liner reset an already-correct
            // floating pane's arranged position on every show.
            check(!svc.Contains("pane.DockPosition = SavedDockPosition(); } catch { }") &&
                  svc.Contains("if (pane.DockPosition != SavedDockPosition())"),
                p + "pre-show dock re-assert only on mismatch");
            check(rib.Contains("internal void EnsureSubscriptions()") &&
                  rib.Contains("_ribbonUi = null;") &&
                  addin.Contains("Ribbon.EnsureSubscriptions();"),
                p + "reused ribbon re-subscribes after shutdown detach");
            check(!svc.Contains("560 DIP"),
                p + "no stale 560 DIP width claim in comments");
        }
    }
}
