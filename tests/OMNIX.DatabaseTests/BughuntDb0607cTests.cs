using System;
using System.IO;

// Database/Word/PPT bug-hunt regressions (base 39fd331, cycle
// 2026-12-25 06:07 Kabul): db0537b backlog — the created-sheet
// content hash still missed borders, alignment, merge topology,
// data validation and conditional formatting, so a user adding
// any of those to a created sheet was deleted by Reject; the PPT
// created-content fingerprint missed table-cell fill/borders,
// table banding/row-height/column-width (captured but never
// hashed), text-run font/hyperlinks and shape-level hyperlinks.
// Fresh: sheet hash missed row/column size+hidden and sheet
// protection; Word section fingerprint missed gutter/mirror/
// vertical-alignment/columns, so a page-setup edit kept the same
// identity and header/footer revert wrote into it.
internal static class BughuntDb0607cTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        SheetHashBacklogCoverage();
        PptFingerprintBacklogCoverage();
        WordSectionFingerprintCoverage();
    }

    private static void SheetHashBacklogCoverage()
    {
        string src = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string hash = Slice(src, "public static string SheetContentHash",
            "public static void StampSheetContentHashes");
        Check(hash.Contains("Borders"),
            "bughunt-db0607c: sheet hash sees cell borders");
        Check(hash.Contains("HorizontalAlignment") &&
              hash.Contains("WrapText"),
            "bughunt-db0607c: sheet hash sees alignment/wrap");
        Check(hash.Contains("MergeArea"),
            "bughunt-db0607c: sheet hash sees merge topology");
        Check(hash.Contains("Validation") &&
              hash.Contains("Formula1"),
            "bughunt-db0607c: sheet hash sees data validation");
        Check(hash.Contains("FormatConditions"),
            "bughunt-db0607c: sheet hash sees conditional formatting");
        Check(hash.Contains("RowHeight") &&
              hash.Contains("ColumnWidth") &&
              hash.Contains("Hidden"),
            "bughunt-db0607c: sheet hash sees row/col size+hidden");
        Check(hash.Contains("ProtectContents"),
            "bughunt-db0607c: sheet hash sees sheet protection");
        Check(hash.Contains("Underline") &&
              hash.Contains("Strikethrough"),
            "bughunt-db0607c: sheet hash sees underline/strike");
    }

    private static void PptFingerprintBacklogCoverage()
    {
        string src = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string fp = Slice(src, "private static bool AppendShapeFingerprint",
            "private static string HashFingerprint");
        Check(fp.Contains("cellfill") || fp.Contains("Cell("),
            "bughunt-db0607c: fingerprint sees table cell fill");
        Check(fp.Contains("ppBorderTop"),
            "bughunt-db0607c: fingerprint sees table cell borders");
        Check(fp.Contains("HorzBanding") &&
              fp.Contains("RowHeights") &&
              fp.Contains("ColumnWidths"),
            "bughunt-db0607c: fingerprint hashes banding/dimensions");
        Check(fp.Contains("Runs("),
            "bughunt-db0607c: fingerprint sees text runs");
        Check(fp.Contains("Hyperlink") &&
              fp.Contains("ppMouseClick"),
            "bughunt-db0607c: fingerprint sees hyperlinks");
        Check(fp.Contains("NameComplexScript"),
            "bughunt-db0607c: fingerprint sees run complex-script font");
    }

    private static void WordSectionFingerprintCoverage()
    {
        string src = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string fp = Slice(src, "public static string SectionFingerprint",
            "public static class WordCapabilityEngine");
        Check(fp.Contains("Gutter"),
            "bughunt-db0607c: section fingerprint sees gutter");
        Check(fp.Contains("MirrorMargins"),
            "bughunt-db0607c: section fingerprint sees mirror margins");
        Check(fp.Contains("VerticalAlignment"),
            "bughunt-db0607c: section fingerprint sees vertical align");
        Check(fp.Contains("TextColumns"),
            "bughunt-db0607c: section fingerprint sees columns");
    }

    private static string Slice(string text, string start, string end)
    {
        int at = text.IndexOf(start, StringComparison.Ordinal);
        if (at < 0) return "";
        int stop = text.IndexOf(end, at + start.Length,
            StringComparison.Ordinal);
        return stop > at ? text.Substring(at, stop - at) : "";
    }

    private static string Source(params string[] parts)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = dir;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = Directory.GetParent(dir) == null
                ? null : Directory.GetParent(dir).FullName;
        }
        throw new FileNotFoundException(string.Join("/", parts));
    }
}
