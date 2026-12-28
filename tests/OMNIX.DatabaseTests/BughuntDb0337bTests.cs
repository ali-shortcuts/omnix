using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Excel/Word/PPT bug-hunt regressions (base c945c29, cycle
// 2026-12-25 03:37 Kabul): 03:07 backlog — PPT placeholder guard on
// layout reject, text-only table row/col rebuild, Word section
// identity beyond link, Excel shape.text mixed-run flattening —
// plus fresh: PPT layout master identity, merged-cell rebuild,
// Excel duplicate shape id.
internal static class BughuntDb0337bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        PptLayoutPlaceholder();
        PptTableRebuild();
        WordSectionIdentity();
        ExcelShapeMixedRuns();
    }

    // Layout snapshot captured name/index only: Apply could drop a
    // content placeholder the new layout lacks and Reject recreated
    // at best an empty placeholder, read-back (layout only) passing.
    private static void PptLayoutPlaceholder()
    {
        Check(!PowerPointFidelity.LayoutPlaceholderUnrestorable(
                new List<bool> { false, false }, false),
            "bughunt-db0337b: empty placeholders layout reversible");
        Check(PowerPointFidelity.LayoutPlaceholderUnrestorable(
                new List<bool> { false, true }, false),
            "bughunt-db0337b: content placeholder layout unrestorable");
        Check(PowerPointFidelity.LayoutPlaceholderUnrestorable(
                new List<bool>(), true),
            "bughunt-db0337b: failed placeholder probe unrestorable");
        Check(PowerPointFidelity.LayoutPlaceholderUnrestorable(
                null, false),
            "bughunt-db0337b: missing placeholder probe unrestorable");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(CountOf(ppt, "LayoutPlaceholderUnrestorable(slide)") >= 3,
            "bughunt-db0337b: layout capture x2 + revert probe wired",
            CountOf(ppt, "LayoutPlaceholderUnrestorable(slide)")
                .ToString());
        Check(ppt.Contains("slide master/design has changed"),
            "bughunt-db0337b: layout revert master identity guard");
    }

    // Table snapshot is text/sizes/banding only: deleting a text
    // row/column and Reject re-adding it lost fill/borders/runs/
    // hyperlinks (merged spans too) while text read-back passed.
    private static JournalPptTableState Table()
    {
        return new JournalPptTableState
        {
            Rows = 2, Columns = 2,
            CellTexts = new List<string> { "a", "b", "", "" }
        };
    }

    private static void PptTableRebuild()
    {
        Check(PowerPointFidelity.TableRebuildUnrestorable(
                Table(), "table.delete_row", 1, 0),
            "bughunt-db0337b: delete text row rebuild unrestorable");
        Check(!PowerPointFidelity.TableRebuildUnrestorable(
                Table(), "table.delete_row", 2, 0),
            "bughunt-db0337b: delete empty row stays reversible");
        Check(PowerPointFidelity.TableRebuildUnrestorable(
                Table(), "table.delete_column", 0, 2),
            "bughunt-db0337b: delete text column rebuild unrestorable");
        Check(!PowerPointFidelity.TableRebuildUnrestorable(
                Table(), "table.add_row", 0, 0) &&
              !PowerPointFidelity.TableRebuildUnrestorable(
                Table(), "table.banding", 0, 0),
            "bughunt-db0337b: add/banding not rebuild-blocked");
        Check(PowerPointFidelity.TableRebuildUnrestorable(
                Table(), "table.delete_row", 9, 0) &&
              PowerPointFidelity.TableRebuildUnrestorable(
                null, "table.delete_column", 0, 1),
            "bughunt-db0337b: corrupt delete target fails closed");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(CountOf(ppt, "TableRebuildUnrestorable(") >= 2 &&
              CountOf(ppt, "TableHasMergedCells(") >= 3,
            "bughunt-db0337b: table capture+revert rebuild/merged wired",
            CountOf(ppt, "TableHasMergedCells(").ToString());
    }

    // Header/footer addressed its section by index only: inserting
    // or deleting a section shifted Reject onto a different section
    // (same after-text there) and read-back passed on the wrong one.
    private static void WordSectionIdentity()
    {
        Check(WordReview.SectionIdentityMatches(
                3, "fp-a", 3, "fp-a"),
            "bughunt-db0337b: same section identity matches");
        Check(!WordReview.SectionIdentityMatches(
                3, "fp-a", 4, "fp-a"),
            "bughunt-db0337b: section inserted identity refused");
        Check(!WordReview.SectionIdentityMatches(
                3, "fp-a", 3, "fp-b"),
            "bughunt-db0337b: section replaced identity refused");
        Check(!WordReview.SectionIdentityMatches(
                3, "fp-a", 3, null),
            "bughunt-db0337b: unreadable live identity refused");
        Check(WordReview.SectionIdentityMatches(
                0, null, 5, "fp-b"),
            "bughunt-db0337b: legacy entry keeps index guard only");
        var snap = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordHeaderFooterText,
            WordSectionIndex = 2, WordSectionCount = 3,
            WordSectionFingerprint = "fp-a", WordStory = "header",
            BeforeText = "old", AfterText = "new"
        };
        var copy = snap.ForPartialFailure();
        Check(copy.WordSectionCount == 3 &&
              copy.WordSectionFingerprint == "fp-a",
            "bughunt-db0337b: partial copy keeps section identity");
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("SectionFingerprint(section)") &&
              word.Contains("SectionIdentityMatches"),
            "bughunt-db0337b: Word capture+revert section identity wired");
    }

    // Excel shape.text snapshot is plain text: Reject flattened
    // mixed runs (PPT 03:07 parity). Duplicate shape id also let
    // revert resolve text into the wrong shape.
    private static void ExcelShapeMixedRuns()
    {
        Check(PowerPointFidelity.TextRunsUnrestorable(
                new List<string> { "Calibri|11|0", "Calibri|11|-1" },
                false),
            "bughunt-db0337b: excel mixed runs unrestorable");
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        Check(excel.Contains("ShapeTextRunsUnrestorable(shape)") &&
              excel.Contains("Characters[i, 1]"),
            "bughunt-db0337b: excel shape capture probes runs");
        Check(excel.Contains("ShapeIdAmbiguous(ws, shape.ID)") &&
              excel.Contains("shares this shape id"),
            "bughunt-db0337b: excel duplicate shape id guarded");
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = Path.Combine(path, part);
            if (File.Exists(path)) return File.ReadAllText(path);
            cwd = Directory.GetParent(cwd) == null
                ? null : Directory.GetParent(cwd).FullName;
        }
        return "";
    }

    private static int CountOf(string text, string needle)
    {
        return text.Split(new[] { needle },
            StringSplitOptions.None).Length - 1;
    }
}
