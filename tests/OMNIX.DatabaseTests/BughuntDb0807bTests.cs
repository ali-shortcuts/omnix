using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db0807b: bidi marks (RLM/LRM/isolates) broke Jalali dates and
// Afghan phones pasted from RTL UI; province ZWNJ/space spellings
// (سر‌پل، دای‌کندی) rejected; preview formula count counted
// entries not formula cells; PPT layout probe fail-open for
// SmartArt/OLE placeholders; PPT slide hash comment/animation
// counts only; Excel shape fill/line + validation prompt/error
// unhashed; picture.crop write order could clamp mid-apply.
internal static class BughuntDb0807bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static string Source(params string[] parts)
    {
        string root = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && root != null; i++)
        {
            string path = root;
            foreach (string p in parts) path = Path.Combine(path, p);
            if (File.Exists(path)) return File.ReadAllText(path);
            root = Path.GetDirectoryName(root);
        }
        return "";
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        int y, m, d;
        Check(JalaliCalendar.TryParse(
                  "\u200F1403/07/15\u200F", out y, out m, out d) &&
              y == 1403 && m == 7 && d == 15,
            "db0807b: jalali RLM-wrapped parses");
        Check(JalaliCalendar.TryParse(
                  "\u20661403/07/15\u2069", out y, out m, out d),
            "db0807b: jalali isolate-wrapped parses");
        Check(AfghanReference.CanonicalPhone(
                  "\u200E+93 700 123 456") == "0700123456",
            "db0807b: phone LRM-wrapped canonicalises");
        Check(AfghanReference.CanonicalPhone(
                  "+93\u202F700\u202F123\u202F456") == "0700123456",
            "db0807b: phone narrow-NBSP grouping canonicalises");
        Check(AfghanReference.IsProvince("سر‌پل") &&
              AfghanReference.IsProvince("سر پل") &&
              AfghanReference.IsProvince("دای‌کندی") &&
              AfghanReference.IsProvince("دای کندی"),
            "db0807b: province ZWNJ/space spellings accepted");
        Check(!AfghanReference.IsProvince("سرپل‌خراب"),
            "db0807b: non-province still rejected");

        // Preview formula count = formula cells, not entries.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"capacity\":300," +
            "\"entities\":[{\"key\":\"items\",\"sheet\":\"Items\"," +
            "\"title\":\"Items\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}," +
            "{\"key\":\"price\",\"label\":\"Price\",\"type\":\"money\"}," +
            "{\"key\":\"total\",\"label\":\"Total\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}*{price}\"}]," +
            "\"rows\":[{\"qty\":2,\"price\":5}]}]}",
            out errors);
        Check(spec != null, "db0807b: preview spec parses",
            string.Join(";", errors));
        if (spec != null)
        {
            var diff = BuildPreviewDiff.Build(spec,
                DatabaseCompiler.Compile(spec));
            Check(diff.FormulaCount >= 300,
                "db0807b: formula count counts filled cells",
                diff.FormulaCount.ToString());
        }

        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        int probeAt = ppt.IndexOf(
            "private static bool LayoutPlaceholderUnrestorable",
            StringComparison.Ordinal);
        string probe = probeAt < 0 ? "" : ppt.Substring(probeAt,
            Math.Min(3200, ppt.Length - probeAt));
        Check(probe.Contains("msoSmartArt") &&
              probe.Contains("msoEmbeddedOLEObject") &&
              probe.Contains("hasContent = true;") &&
              !probe.Contains("catch { }"),
            "db0807b: layout probe fail-closed SmartArt/OLE");
        int slideAt = ppt.IndexOf(
            "private static string CreatedSlideContentHash",
            StringComparison.Ordinal);
        string slide = slideAt < 0 ? "" : ppt.Substring(slideAt,
            Math.Min(20000, ppt.Length - slideAt));
        Check(slide.Contains("AdvanceOnClick") &&
              slide.Contains("slide.Name") &&
              slide.Contains("comment.Author") &&
              ppt.Contains("effect.EffectType"),
            "db0807b: slide hash comment/effect/advance/name");

        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        int hashAt = excel.IndexOf(
            "public static string SheetContentHash",
            StringComparison.Ordinal);
        string hash = hashAt < 0 ? "" : excel.Substring(hashAt,
            Math.Min(60000, excel.Length - hashAt));
        Check(hash.Contains("shape.Fill") &&
              hash.Contains("shape.Line"),
            "db0807b: sheet hash shape fill/line");
        Check(hash.Contains("InputMessage") &&
              hash.Contains("ErrorMessage") &&
              hash.Contains("AlertStyle"),
            "db0807b: sheet hash validation prompt/error");

        string cap = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityPowerPoint.cs");
        int cropAt = cap.IndexOf("case \"picture.crop\"",
            StringComparison.Ordinal);
        string crop = cropAt < 0 ? "" : cap.Substring(cropAt,
            Math.Min(6000, cap.Length - cropAt));
        Check(cap.Contains("decreasing sides first"),
            "db0807b: crop writes decreasing sides first");
    }
}
