using System;
using System.IO;

// db0637 (2026-12-25 06:37 Kabul): CS1513 missing brace in
// PrepareCapability (real, identical at parent); PPT fingerprint
// hashed -1 unknown banding/dims instead of failing closed; Excel
// bulk (>5000) hash missed validation entirely and row/col dims
// were skipped on tall/wide sheets; shape/table identity in sheet
// hash missed geometry/text/style/totals; Word section fingerprint
// missed paper size, column line/spacing, line-numbering detail.
internal static class BughuntDb0637Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string hash = Slice(excel,
            "public static string SheetContentHash",
            "public static void StampSheetContentHashes");
        // G1: try block closed before its catch (CS1513).
        Check(excel.Contains("                }\n            }\n" +
              "            catch { /* targeting"),
            "bughunt-db0637: PrepareCapability try closed before catch");
        // G2: bulk validation via SpecialCells, fail-closed cap.
        Check(hash.Contains("xlCellTypeAllValidation"),
            "bughunt-db0637: bulk hash sees validation cells");
        Check(hash.Contains("validationbulk|"),
            "bughunt-db0637: bulk validation hashed per cell");
        // G3: tall/wide dims bulk markers, not skipped.
        Check(hash.Contains("dimsbulk|"),
            "bughunt-db0637: tall/wide row-col dims bulk-hashed");
        // G4: shape geometry/text, table style/totals.
        Check(hash.Contains("shape.Left") && hash.Contains("shape.Rotation"),
            "bughunt-db0637: sheet hash sees shape geometry");
        Check(hash.Contains("ShowTotals") &&
              hash.Contains("ShowTableStyleRowStripes"),
            "bughunt-db0637: sheet hash sees table style flags");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string fp = Slice(ppt, "private static bool AppendShapeFingerprint",
            "private static string HashFingerprint");
        // G5: unknown banding/dims fail closed, never hashed as -1.
        Check(fp.Contains("table.HorzBanding < 0"),
            "bughunt-db0637: PPT unknown banding fails closed");
        Check(fp.Contains("Exists(h => h <= 0)") ||
              fp.Contains("Exists(w => w <= 0)"),
            "bughunt-db0637: PPT unknown row/col size fails closed");
        string word = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string sec = Slice(word, "public static string SectionFingerprint",
            "public static class WordCapabilityEngine");
        Check(sec.Contains("PaperSize"),
            "bughunt-db0637: section fingerprint sees paper size");
        Check(sec.Contains("LineBetween"),
            "bughunt-db0637: section fingerprint sees column line");
        Check(sec.Contains("CountBy") && sec.Contains("RestartMode"),
            "bughunt-db0637: section fingerprint sees line numbering");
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
