using System;
using System.IO;

// db0307d27 (2026-12-27 03:07 Kabul, database lane). Backlog:
// (1) OutlineLevel mixed-range dim identity; (2) grouped-sheet
// transient false-block; (3) adaptive budget overflow evidence;
// (4) threaded comments absent from PIA 15. Fresh: bulk per-edge
// borders + merge topology, manual page breaks, query tables,
// scenarios, allow-edit ranges, header/footer pictures, sheet
// custom properties, PPT slide index.
internal static class BughuntDb0307d27Tests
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
        Check(hash.Length > 0, "db0307 hash: SheetContentHash found");

        // (1) Dim blocks subdivided only on mixed size/hidden:
        // uniform height/hidden with mixed OutlineLevel read
        // "na" before and after a grouping edit. Outline (and
        // row CustomHeight) must be read before the subdivision
        // decision and an empty/mixed outline must subdivide.
        int dimAt = hash.IndexOf(
            "private static void AddDimBlockLines",
            StringComparison.Ordinal);
        string dim = dimAt < 0 ? "" : hash.Substring(dimAt,
            Math.Min(2600, hash.Length - dimAt));
        Check(dim.Contains("block.OutlineLevel"),
            "db0307 dim: outline read in block");
        Check(dim.Contains("outline.Length == 0"),
            "db0307 dim: mixed outline subdivides");
        Check(dim.Contains("block).CustomHeight"),
            "db0307 dim: row custom-height hashed");
        Check(!dim.Contains(
                "block.OutlineLevel.ToString(inv)"),
            "db0307 dim: no na-collapsing outline read");

        // (2) Grouped sheets are transient window selection,
        // like the selection address deliberately not hashed:
        // ctrl-clicking another tab false-blocked Reject. The
        // restore of the original grouping must stay.
        Check(!hash.Contains("win.SelectedSheets"),
            "db0307 view: grouped sheets not in hash");
        Check(hash.Contains("groupedNames"),
            "db0307 view: grouping still restored");

        // (3) Budget overflow evidence: both adaptive sweeps
        // throw, the hash outer catch returns null, and stamp
        // marks truncated (evidence-only, never partial hash).
        Check(hash.Contains(
                "throw new InvalidOperationException(\n" +
                "                    \"style budget exceeded"),
            "db0307 budget: style overflow throws");
        Check(hash.Contains("dimension budget exceeded"),
            "db0307 budget: dim overflow throws");
        Check(excel.Contains("snapshot.Truncated = true"),
            "db0307 budget: stamp truncates on null hash");
        Check(hash.Contains("catch { return null; }"),
            "db0307 budget: overflow nulls whole hash");

        // (4) Threaded comments: PIA 15 has no
        // CommentsThreaded, so ws.Comments alone let Reject
        // delete a sheet carrying a modern threaded comment.
        // Late-bound enumeration; a host without the member
        // records an honest unsupported marker, other errors
        // fail closed (throw to outer catch).
        foreach (string particle in new[]
        {
            "CommentsThreaded", "\"threadedcomment|\"",
            "threadedcomment|unsupported", "Replies",
            "Resolved"
        })
            Check(hash.Contains(particle),
                "db0307 threaded: " + particle);

        // Fresh: bulk style aggregate borders lose within-cell
        // edge identity (top/bottom swap in one cell of a
        // >5000-cell sheet kept the hash) and merge topology.
        int bulkAt = hash.IndexOf(
            "private static string StyleBulkParticles",
            StringComparison.Ordinal);
        string bulk = bulkAt < 0 ? "" : hash.Substring(bulkAt,
            Math.Min(9000, hash.Length - bulkAt));
        foreach (string particle in new[]
        {
            "xlDiagonalDown", "xlDiagonalUp",
            "used.Borders[edge]", "used.MergeArea.Address"
        })
            Check(bulk.Contains(particle),
                "db0307 bulk: hashes " + particle);

        // Fresh sheet particles never hashed.
        foreach (string particle in new[]
        {
            "ws.HPageBreaks", "ws.VPageBreaks",
            "xlPageBreakManual", "ws.QueryTables",
            "ws.Scenarios", "AllowEditRanges",
            "page.LeftHeaderPicture", "page.RightFooterPicture",
            "ws.CustomProperties"
        })
            Check(hash.Contains(particle),
                "db0307 fresh: hashes " + particle);

        // Fresh PPT: slide order (moving the created slide
        // kept the hash, Reject deleted it from its new place).
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        int pptAt = ppt.IndexOf(
            "private static string CreatedSlideContentHash",
            StringComparison.Ordinal);
        string pptHash = pptAt < 0 ? "" : ppt.Substring(pptAt,
            Math.Min(14000, ppt.Length - pptAt));
        Check(pptHash.Contains("slide.SlideIndex"),
            "db0307 ppt: slide index hashed");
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
