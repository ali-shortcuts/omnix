using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Tools;
using OMNIX.Core.Ui;

// UX lane (Ali 2026-12-31): neon code-bird welcome (only Preview
// + "How can OMNIX help?"), Send returns immediately, live
// follow-along shows/logs real sheet/cell/tool/ribbon.
internal static class UxLaneTests
{
    public static void Run(Action<bool, string> check)
    {
        // --- neon bird layout: readable, bounded, deterministic ---
        var glyphs = NeonBirdLayout.Glyphs();
        check(glyphs.Count > 40 &&
              glyphs.Count <= NeonBirdLayout.MaxGlyphs,
            "ux hero: glyph count bounded (" + glyphs.Count + ")");
        var readable = new HashSet<string>
        {
            "</>", "{}", "[]", "=>", "#", ";", "()",
            "0", "1", "&&", "::", "/*", "*/", "+=", "!="
        };
        bool allReadable = true, inCanvas = true, sized = true;
        var groups = new HashSet<int>();
        foreach (var g in glyphs)
        {
            if (!readable.Contains(g.Text)) allReadable = false;
            if (g.X < 0 || g.Y < 0 ||
                g.X > NeonBirdLayout.CanvasSize ||
                g.Y > NeonBirdLayout.CanvasSize) inCanvas = false;
            if (g.Size < NeonBirdLayout.MinGlyphSize ||
                g.Size > 18 ||
                g.Opacity < NeonBirdLayout.MinGlyphOpacity ||
                g.Opacity > 1) sized = false;
            groups.Add(g.TwinkleGroup);
        }
        check(allReadable, "ux hero: every glyph is readable code");
        check(inCanvas, "ux hero: glyphs inside canvas");
        check(sized && NeonBirdLayout.MinGlyphSize >= 11 &&
              NeonBirdLayout.MinGlyphOpacity >= 0.75,
            "ux hero: glyph size/opacity readable floor (11px/0.75)");
        check(groups.Count == 3, "ux hero: three twinkle groups");
        var again = NeonBirdLayout.Glyphs();
        check(again.Count == glyphs.Count &&
              again[0].Text == glyphs[0].Text &&
              Math.Abs(again[10].X - glyphs[10].X) < 0.001,
            "ux hero: layout deterministic across opens");

        // --- orbit transform math ---
        double x0, y0, x1, y1, x2, y2;
        NeonBirdLayout.OrbitPoint(0, out x0, out y0);
        NeonBirdLayout.OrbitPoint(Math.PI, out x1, out y1);
        NeonBirdLayout.OrbitPoint(Math.PI / 2, out x2, out y2);
        check(Math.Abs((x0 + x1) / 2 - NeonBirdLayout.ACenterX) < 0.01 &&
              Math.Abs((y0 + y1) / 2 - NeonBirdLayout.ACenterY) < 0.01,
            "ux hero: orbit centred on the A");
        check(x0 > NeonBirdLayout.ACenterX + 90 && y0 < NeonBirdLayout.ACenterY,
            "ux hero: orbit tilted (node rises right, like image)");
        check(Math.Abs(x2 - NeonBirdLayout.ACenterX) > 5,
            "ux hero: orbit is an ellipse, not a circle");

        // --- pause hidden / busy / reduced motion ---
        check(NeonBirdLayout.ShouldAnimate(true, false, true),
            "ux hero: animates visible+idle");
        check(!NeonBirdLayout.ShouldAnimate(false, false, true),
            "ux hero: pauses hidden");
        check(!NeonBirdLayout.ShouldAnimate(true, true, true),
            "ux hero: pauses busy");
        check(!NeonBirdLayout.ShouldAnimate(true, false, false),
            "ux hero: pauses reduced-motion");

        // --- live follow display + journal text ---
        check(LiveFollow.StatusText("insert_formula", "فروش",
                  "D2", "TabFormulas") ==
              "OMNIX ▸ insert_formula · فروش!D2 · Formulas",
            "ux follow: status shows tool/sheet/cell/ribbon");
        check(LiveFollow.StatusText("", "", "", "") == "",
            "ux follow: empty status when nothing real");
        check(LiveFollow.RibbonLabel("TabHome") == "Home" &&
              LiveFollow.RibbonLabel("Data") == "Data",
            "ux follow: ribbon label humanized");
        string detail = LiveFollow.JournalDetail("shown",
            "TabInsert", "abc123", "B7");
        check(detail.Contains("outcome=shown") &&
              detail.Contains("ribbon=TabInsert") &&
              detail.Contains("sheetHash=abc123") &&
              detail.Contains("cell=B7"),
            "ux follow: journal detail exact");
        check(!LiveFollow.JournalDetail("shown;evil", "TabHome",
                  "h", "A1").Contains("shown;evil"),
            "ux follow: journal detail sanitized");

        // --- source wiring guards ---
        string root = Directory.GetCurrentDirectory();
        string xaml = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        check(xaml.Contains("OMNIX.NeonBirdCanvas") &&
              xaml.Contains("S.Preview.Badge") &&
              xaml.Contains("S.Chat.EmptyTitle") &&
              !xaml.Contains("S.Preview.Note"),
            "ux hero: only Preview + question texts in welcome");
        string hero = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.HeroTools.cs");
        check(hero.Contains("NeonBirdLayout.ShouldAnimate") &&
              hero.Contains("DispatcherPriority.Background") &&
              hero.Contains("Unloaded +="),
            "ux hero: pause hidden/busy wired, background timer");
        string controller = Read(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs");
        check(controller.Contains(
                  "DispatcherPriority.Background") &&
              controller.Contains("await UiPump.YieldAsync()") &&
              controller.Contains("ClearLiveFollow"),
            "ux send: background post + yields + follow clear");
        // Busy/elapsed BEFORE the synchronous COM context read.
        int busyAt = controller.IndexOf(
            "View.Chat.SetBusy(true);",
            StringComparison.Ordinal);
        int refreshAt = controller.IndexOf(
            "RefreshContextBar(forSend: true);",
            StringComparison.Ordinal);
        check(busyAt >= 0 && refreshAt > busyAt &&
              controller.Contains("bool forSend = false"),
            "ux send: busy paints before COM context read");
        // Lane C neon perf/robustness wiring.
        int cacheModes = xaml.Split(
            new[] { "CacheMode=\"BitmapCache\"" },
            StringSplitOptions.None).Length - 1;
        check(cacheModes >= 3,
            "ux C: glow elements bitmap-cached (" + cacheModes +
            "), blur not re-rastered per tick");
        check(hero.Contains("0.925 + 0.075") &&
              !hero.Contains("0.72 + 0.28"),
            "ux hero: twinkle floor keeps glyphs readable");
        check(hero.Contains("NeonGlyphFont") &&
              hero.IndexOf("_neonBuilt = true",
                  StringComparison.Ordinal) >
              hero.IndexOf("NeonCore.RenderTransform",
                  StringComparison.Ordinal) &&
              hero.Contains("_twinkleLayers[i].Opacity = 1"),
            "ux C: shared glyph font, build-retry, pause resets");
        string excel = Read(root,
            "src/OMNIX.Core/Context/ExcelHostAdapter.cs");
        check(excel.Contains("\"live_follow\"") &&
              excel.Contains("_app.StatusBar") &&
              excel.Contains("outcome = \"throttled\"") &&
              excel.Contains("ClearLiveFollow"),
            "ux follow: excel status bar + journal wired");
    }

    private static string Read(string root, string rel)
    {
        string path = Path.Combine(root, rel);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }
}
