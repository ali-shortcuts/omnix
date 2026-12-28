using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 4b7b70a, cycle
// 2026-12-24 12:37 Kabul). COM-bound fixes are source contracts,
// as in previous shards. Where final already had a stronger
// form (CapabilityArgs.Has null semantics instead of
// PowerPointFidelity.HasArg at the apply gates), assertions
// check that.
internal static class BughuntDb1237Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static string Src(string path)
    { return System.IO.File.ReadAllText(path); }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        PptJsonNullArgs();
        WordLetterLongParagraph();
        ParagraphWriteLocalizedIndex();
        StyleCreateComplexScript();
        DirectionLanguageBi();
    }

    private static void PptJsonNullArgs()
    {
        // {"visible":null} is a JValue null, not C# null: every
        // a["x"] != null gate in the PowerPoint lane treated it as
        // supplied and applied the fallback (footer/legend hidden,
        // crop reset to 0, banding off, transition/animation
        // duration forced to 1s) while validation/journal HasArg
        // read the same null as "not supplied".
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(!ppt.Contains("a[\"visible\"] != null") &&
              !ppt.Contains("a[\"visible\"] == null") &&
              !ppt.Contains("a[\"seconds\"] != null") &&
              !ppt.Contains("a[\"seconds\"] == null") &&
              !ppt.Contains("a[\"left\"] != null") &&
              !ppt.Contains("a[\"horizontal\"] != null") &&
              !ppt.Contains("a[\"firstRow\"] != null"),
            "bughunt-db1237: ppt JSON null means not supplied");
        Check(ppt.Contains("CapabilityArgs.Has(a, \"visible\")") &&
              ppt.Contains("CapabilityArgs.Has(a, \"seconds\")"),
            "bughunt-db1237: ppt gates use null-aware Has");
        // Same root in the Excel/media lanes: bandedRows:null
        // turned banding off, inputTitle:null cleared the title,
        // midColor:null made a 3-colour scale, width:null resized
        // to the fallback, fontSize:null restyled at 11pt.
        string excel = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityExcel.cs");
        string media = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs");
        Check(!excel.Contains("a[\"bandedRows\"] != null") &&
              !excel.Contains("a[\"inputTitle\"] != null") &&
              !excel.Contains("a[\"midColor\"] != null") &&
              !excel.Contains("a[\"stop\"] == null") &&
              excel.Contains("CapabilityArgs.Has(a, \"bandedRows\")"),
            "bughunt-db1237: excel JSON null means not supplied");
        Check(!media.Contains("a[\"width\"] != null") &&
              !media.Contains("a[\"fontSize\"] != null") &&
              !media.Contains("a[\"seconds\"] != null") &&
              media.Contains("CapabilityArgs.Has(a, \"width\")"),
            "bughunt-db1237: media JSON null means not supplied");
        var args = JObject.Parse("{\"visible\":null,\"seconds\":2}");
        Check(!PowerPointFidelity.HasArg(args, "visible") &&
              PowerPointFidelity.HasArg(args, "seconds"),
            "bughunt-db1237: HasArg distinguishes JSON null");
        // Compact gates (a["size"]!=null) in engine/extensions and
        // the Excel validation plan had the same root.
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string ext = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        string plan = Src(
            "src/OMNIX.Core/Context/ExcelCapabilityPlan.cs");
        Check(!engine.Contains("a[\"size\"]!=null") &&
              !ext.Contains("a[\"left\"]!=null") &&
              !plan.Contains("a[\"midColor\"] == null") &&
              !plan.Contains("a[\"fontSize\"] != null"),
            "bughunt-db1237: compact null gates fixed everywhere");
    }

    private static void WordLetterLongParagraph()
    {
        // One 5,000-char paragraph is inside the stated
        // MaxBodyChars=20000 budget but died on a hidden
        // per-paragraph 4000 cap.
        string body = new string('ا', 5000);
        var letter = WordLane.PlanLetter(new JObject
        {
            ["subject"] = "موضوع",
            ["body"] = body
        });
        Check(letter.JoinedText.Contains(body),
            "bughunt-db1237: letter long single paragraph plans");
    }

    private static void ParagraphWriteLocalizedIndex()
    {
        // paragraph.write rejected "۲"/2.0/"Title" while every
        // other Word capability accepts Persian digits and
        // normalizes enum casing; {"rtl":null} also threw.
        // COM-bound file: source contract, as in previous shards.
        string writer = Src(
            "src/OMNIX.Core/Tools/WordParagraphWriter.cs");
        Check(writer.Contains("ParagraphIndex(a)") &&
              writer.Contains("NormalizeNumericText") &&
              !writer.Contains("(int)a[\"paragraph\"]") &&
              writer.Contains("ToLowerInvariant()") &&
              writer.Contains("a[name].Type!=JTokenType.Null"),
            "bughunt-db1237: paragraph.write localized index");
    }

    private static void StyleCreateComplexScript()
    {
        // style.create set only Font.Name/Size/Bold: Dari text in
        // the new style kept the default complex-script font.
        string media = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs");
        Check(media.Contains("style.Font.NameBi = fontName") &&
              media.Contains("style.Font.SizeBi =") &&
              media.Contains("style.Font.BoldBi ="),
            "bughunt-db1237: style.create sets complex-script font");
    }

    private static void DirectionLanguageBi()
    {
        // selection.direction/language set only LanguageID; Word
        // proofing for Dari/Arabic runs: LanguageID is the
        // complex-script language, LanguageIDOther the Latin one
        // (Word PIA has no Range.LanguageIDBi).
        string lane = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        string ext = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        Check(lane.Contains("sel.Range.LanguageIDOther"),
            "bughunt-db1237: direction sets LanguageIDOther");
        Check(ext.Contains("sel.Range.LanguageIDOther"),
            "bughunt-db1237: selection.language sets LanguageIDOther");
    }
}
