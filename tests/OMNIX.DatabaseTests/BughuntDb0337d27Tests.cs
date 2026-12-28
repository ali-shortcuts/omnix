using System;
using System.IO;

// db0337d27 (2026-12-27 03:37 Kabul, database lane). Backlog:
// (1) threaded comments on hosts without CommentsThreaded;
// (2) CustomHeight mixed signalling; (3) Word hash paths.
// Fresh: Excel rich-text runs, odd/even/first header-footer
// text + picture geometry, sparkline first/last colours,
// form-control shape particles, allow-edit users, sheet
// flags, query/chart/axis/series particles; PPT comment
// initials, slide layout, background back/transparency.
internal static class BughuntDb0337d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        int hashAt = excel.IndexOf(
            "public static string SheetContentHash",
            StringComparison.Ordinal);
        string hash = hashAt < 0 ? "" : excel.Substring(hashAt);
        int hashEnd = hash.IndexOf(
            "private static string CfRuleHashLine",
            StringComparison.Ordinal);
        if (hashEnd > 0) hash = hash.Substring(0, hashEnd);
        Check(hash.Length > 0, "db0337 hash: SheetContentHash found");

        // (2) CustomHeight mixed: Convert.ToBoolean(null) is
        // False, so a block with some custom-height rows (same
        // height/hidden/outline) read "False" exactly like a
        // uniform block and toggling another row's custom flag
        // at the same height kept the hash. The raw value must
        // be read, mixed (null -> "") must subdivide, and the
        // column twin CustomWidth was not hashed at all.
        int dimAt = hash.IndexOf(
            "private static void AddDimBlockLines",
            StringComparison.Ordinal);
        string dim = dimAt < 0 ? "" : hash.Substring(dimAt,
            Math.Min(3000, hash.Length - dimAt));
        Check(dim.Contains("block).CustomHeight") &&
              dim.Contains("block).CustomWidth"),
            "db0337 dim: custom height+width read raw");
        Check(!dim.Contains(
                "Convert.ToBoolean(\n                    block.CustomHeight)"),
            "db0337 dim: no null-to-False custom collapse");
        Check(dim.Contains("custom.Length == 0"),
            "db0337 dim: mixed custom subdivides");

        // (1) Threaded comments, unsupported host: Excel 365
        // writes a legacy shadow note ("[Threaded comment]..."
        // author "tc=<id>") that old Excel enumerates via
        // ws.Comments. Presence was hashed, but a reply/resolve
        // /text edit saved from new Excel leaves the shadow
        // byte-identical, so Reject deleted the edited thread.
        // A shadow on an unsupported host must fail closed
        // (throw -> null hash), while a sheet with no shadow
        // keeps the honest unsupported marker (no false-block
        // of every old-host sheet).
        int threadedAt = hash.IndexOf(
            "private static void AddThreadedCommentLines",
            StringComparison.Ordinal);
        string threaded = threadedAt < 0 ? "" :
            hash.Substring(threadedAt,
                Math.Min(5000, hash.Length - threadedAt));
        Check(threaded.Contains("[Threaded comment]"),
            "db0337 threaded: shadow text detected");
        Check(threaded.Contains("\"tc=\""),
            "db0337 threaded: shadow author detected");
        Check(threaded.Contains(
                "threaded comment shadow on unsupported host"),
            "db0337 threaded: shadow fails closed");
        Check(threaded.Contains("threadedcomment|unsupported"),
            "db0337 threaded: no-shadow marker kept");

        // Fresh Excel: rich-text runs. A cell whose characters
        // differ in font reads mixed (empty) for every font
        // particle; moving the bold from one word to another
        // stayed mixed-before/mixed-after and Reject deleted
        // the user's rich formatting. Per-character runs must
        // be hashed when the cell font is mixed, in both the
        // per-cell branch and single-cell bulk blocks.
        Check(hash.Contains("RichTextParticle"),
            "db0337 rich: run particle helper");
        Check(hash.Contains("cell.Characters[") ||
              hash.Contains(".Characters["),
            "db0337 rich: characters enumerated");
        Check(hash.Contains("rich:"),
            "db0337 rich: run signature in hash");

        // Fresh Excel sheet particles never hashed.
        foreach (string particle in new[]
        {
            // Odd/even/first-page header-footer text: only the
            // odd LeftHeader... particles were hashed, so a
            // first-page/even header edit was invisible.
            "page.LeftHeader", "page.EvenPage.LeftHeader",
            "page.FirstPage.LeftHeader", "page.LeftFooter",
            "page.EvenPage.LeftFooter", "page.FirstPage.LeftFooter",
            // Header/footer picture geometry (filename only).
            "page.LeftHeaderPicture", "picture.Width",
            "picture.Brightness", "picture.CropLeft",
            "page.RightFooterPicture",
            // Sparkline first/last point colours (display
            // flags hashed, colours not).
            "group.Points.Firstpoint.Color", "group.Points.Lastpoint.Color",
            // Form-control shape state (linked cell/value).
            "shape.ControlFormat.LinkedCell",
            "shape.ControlFormat.ListFillRange",
            "shape.FormControlType",
            // Allow-edit range users.
            "range.Users",
            // Sheet flags.
            "ws.DisplayRightToLeft", "ws.EnableCalculation",
            "ws.ProtectDrawingObjects", "ws.ProtectScenarios",
            "ws.FilterMode",
            // Query table / table / chart / axis / series.
            "query.QueryType", "query.FillAdjacentFormulas",
            "table.SourceType",
            "chart.Chart.Rotation", "chart.Chart.PlotVisibleOnly",
            "axis.BaseUnit", "axis.TickLabels.Font",
            "series.Explosion", "series.MarkerSize"
        })
            Check(hash.Contains(particle),
                "db0337 fresh: hashes " + particle);

        // (3) Word hash path: WordParaStateSignature was stored
        // raw and journal-capped at 1000 chars without marking
        // truncated, so a long signature (many paragraphs /
        // long style+font names) persisted truncated and the
        // revert compare full-vs-truncated always false-blocked
        // Reject. The signature must be a fixed-length hash.
        // Paragraphs past 50 contributed only their count, so
        // realigning paragraph 60 was invisible; every
        // paragraph must be signed up to an honest cap (null
        // past it). Character/paragraph particles beyond the
        // original subset (all-caps, hidden, superscript,
        // shading, borders, tab stops, language...) were
        // invisible to the guard and clobbered by revert.
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        int sigAt = word.IndexOf(
            "internal static string WordParaStateSignature",
            StringComparison.Ordinal);
        string sig = sigAt < 0 ? "" : word.Substring(sigAt,
            Math.Min(14000, word.Length - sigAt));
        Check(sig.Contains("GuardHash(signature)"),
            "db0337 word: signature stored as fixed hash");
        Check(!sig.Contains("paraCount <= 50"),
            "db0337 word: no 50-paragraph blind spot");
        Check(sig.Contains("paraCount > 2000"),
            "db0337 word: paragraph cap fails closed");
        foreach (string particle in new[]
        {
            "Font.AllCaps", "Font.SmallCaps", "Font.Hidden",
            "Font.DoubleStrikeThrough", "Font.Superscript",
            "Font.Subscript", "Font.NameAscii",
            "Font.NameFarEast", "Font.UnderlineColor",
            "Format.SpaceBeforeAuto", "Format.SpaceAfterAuto",
            "Format).ContextualSpacing", "Format.Shading",
            "Format.Borders", "Format.TabStops",
            "range.LanguageID", "range.NoProofing",
            "each.OutlineLevel"
        })
            Check(sig.Contains(particle),
                "db0337 word: hashes " + particle);

        // Fresh PPT: comment initials, slide layout enum,
        // background back colour/transparency.
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        int pptAt = ppt.IndexOf(
            "private static string CreatedSlideContentHash",
            StringComparison.Ordinal);
        string pptHash = pptAt < 0 ? "" : ppt.Substring(pptAt,
            Math.Min(20000, ppt.Length - pptAt));
        foreach (string particle in new[]
        {
            "comment.AuthorInitials", "slide.Layout",
            "Background.Fill.BackColor",
            "Background.Fill.Transparency"
        })
            Check(pptHash.Contains(particle),
                "db0337 ppt: hashes " + particle);
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "Tools", "Tools.cs")))
                break;
            cwd = Path.GetDirectoryName(cwd);
        }
        string path = cwd ?? Directory.GetCurrentDirectory();
        foreach (string part in parts)
            path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }
}
