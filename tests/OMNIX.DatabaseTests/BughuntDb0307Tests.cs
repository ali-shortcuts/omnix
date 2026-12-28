using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Excel/Word/PPT bug-hunt regressions (base 223861b, cycle
// 2026-12-25 03:07 Kabul): Excel unstamped after-cells, PPT mixed
// runs/hyperlinks, Word linked header/footer + find/replace revert.
internal static class BughuntDb0307Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        ExcelUnstamped();
        PptMixedRuns();
        WordHeaderFooterIdentity();
        WordFindReplaceRevert();
    }

    private static JournalEntry Entry(JournalSnapshot snap)
    {
        return new JournalEntry
        {
            Host = "Excel", State = JournalState.PendingReview,
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\Docs\Book.xlsx"),
            Snapshot = snap
        };
    }

    // StampAfterCells swallowed every failure (no workbook, sheet
    // gone, COM throw) leaving Truncated=false and AfterCells=null:
    // Reject then restored before-cells with NO after-guard, erasing
    // later user edits. Unstamped ExcelRange must be evidence-only.
    private static void ExcelUnstamped()
    {
        var cells = new List<JournalCellSnapshot>
        {
            new JournalCellSnapshot
            { Row = 1, Col = 1, Kind = "text", Value = "old" }
        };
        Check(!Entry(new JournalSnapshot
        {
            Kind = JournalRevertKind.ExcelRange, Sheet = "S",
            Address = "A1", Cells = cells
        }).Reversible,
            "bughunt-db0307: unstamped ExcelRange not reversible");
        Check(!Entry(new JournalSnapshot
        {
            Kind = JournalRevertKind.ExcelRange, Sheet = "S",
            Address = "A1", Cells = cells,
            AfterCells = new List<JournalCellSnapshot>()
        }).Reversible,
            "bughunt-db0307: empty AfterCells not reversible");
        Check(Entry(new JournalSnapshot
        {
            Kind = JournalRevertKind.ExcelRange, Sheet = "S",
            Address = "A1", Cells = cells,
            AfterCells = new List<JournalCellSnapshot>
            {
                new JournalCellSnapshot
                { Row = 1, Col = 1, Kind = "text", Value = "new" }
            }
        }).Reversible,
            "bughunt-db0307: stamped ExcelRange stays reversible");
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        int at = excel.IndexOf("StampAfterCells(Excel.Application",
            StringComparison.Ordinal);
        string body = at < 0 ? "" : excel.Substring(at,
            Math.Min(1600, excel.Length - at));
        Check(body.Contains("snapshot.Truncated = true") &&
              CountOf(body, "snapshot.Truncated = true") >= 2,
            "bughunt-db0307: stamp failure marks snapshot truncated",
            body.Length.ToString());
    }

    // shape.text / table.cell_text / notes snapshot only plain text:
    // Reject rewrote BeforeText flattening mixed runs and dropping
    // hyperlinks/click actions, then reported success.
    private static void PptMixedRuns()
    {
        Check(!PowerPointFidelity.TextRunsUnrestorable(
                new List<string> { "Calibri|18|0|0|0" }, false),
            "bughunt-db0307: uniform run restorable");
        Check(PowerPointFidelity.TextRunsUnrestorable(
                new List<string> { "Calibri|18|0|0|0",
                                   "Calibri|18|1|0|0" }, false),
            "bughunt-db0307: mixed runs unrestorable");
        Check(PowerPointFidelity.TextRunsUnrestorable(
                new List<string> { "Calibri|18|0|0|0#action" }, false),
            "bughunt-db0307: hyperlink/action run unrestorable");
        Check(PowerPointFidelity.TextRunsUnrestorable(
                new List<string>(), true),
            "bughunt-db0307: failed run probe unrestorable");
        Check(!PowerPointFidelity.TextRunsUnrestorable(
                new List<string>(), false),
            "bughunt-db0307: empty text restorable");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(ppt.Contains("TextRangeUnrestorable") &&
              CountOf(ppt, "TextRangeUnrestorable(") >= 3,
            "bughunt-db0307: PPT text+notes capture probes runs",
            CountOf(ppt, "TextRangeUnrestorable(").ToString());
    }

    // A LinkToPrevious header/footer is shared with earlier
    // sections: the snapshot captured one section index only, so
    // Reject could leave linked sections with the after-text (or
    // write the wrong section after unlink/insert) and report
    // success. first/even-page writes also enable a PageSetup
    // setting Reject never restores when it was off.
    private static void WordHeaderFooterIdentity()
    {
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("HeaderFooterIdentityBlocker"),
            "bughunt-db0307: Word header/footer identity blocker wired");
        Check(WordReview.HeaderFooterIdentityBlocker(
                true, "header.set", true, true) != null,
            "bughunt-db0307: linked header/footer blocked");
        Check(WordReview.HeaderFooterIdentityBlocker(
                false, "header.first_page", false, true) != null,
            "bughunt-db0307: first-page enabling setting blocked");
        Check(WordReview.HeaderFooterIdentityBlocker(
                false, "footer.even_page", true, false) != null,
            "bughunt-db0307: even-page enabling setting blocked");
        Check(WordReview.HeaderFooterIdentityBlocker(
                false, "header.first_page", true, false) == null &&
              WordReview.HeaderFooterIdentityBlocker(
                false, "header.set", false, false) == null,
            "bughunt-db0307: unlinked/plain header stays reversible");
    }

    // Find/replace revert mutated occurrence by occurrence and
    // returned true with no read-back; duplicate/overlapping
    // positions (tampered journal) double-wrote and still
    // reported success.
    private static void WordFindReplaceRevert()
    {
        string expected;
        Check(WordReview.FindReplaceRevertPreflight(
                "dog and dog", new List<int> { 0, 8 }, "dog", "cat",
                out expected) && expected == "cat and cat",
            "bughunt-db0307: find/replace preflight expected text",
            expected);
        Check(!WordReview.FindReplaceRevertPreflight(
                "dog dog", new List<int> { 0, 0 }, "dog", "cat",
                out expected),
            "bughunt-db0307: duplicate positions refused");
        Check(!WordReview.FindReplaceRevertPreflight(
                "dogdog", new List<int> { 0, 2 }, "dog", "cat",
                out expected),
            "bughunt-db0307: overlapping positions refused");
        Check(!WordReview.FindReplaceRevertPreflight(
                "dog", new List<int> { 1 }, "dog", "cat",
                out expected),
            "bughunt-db0307: occurrence text mismatch refused");
        Check(WordReview.FindReplaceRevertPreflight(
                "", new List<int> { 0, 0 }, "", "aa",
                out expected) && expected == "aaaa",
            "bughunt-db0307: deletion duplicates at one point allowed",
            expected);
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("FindReplaceRevertPreflight") &&
              word.Contains("find/replace revert read-back"),
            "bughunt-db0307: Word revert preflight + read-back wired");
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
