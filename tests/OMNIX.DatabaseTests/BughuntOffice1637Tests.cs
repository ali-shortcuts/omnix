using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Localization;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Bug-hunt lane B 2026-12-22 16:37 (Office tool correctness): regression
// tests for flaws found by particle audit at b5df3f1.
internal static class BughuntOffice1637Tests
{
    public static void Run(Action<bool, string> check)
    {
        // Totals SUMIFS on its own sheet must not carry a sheet qualifier:
        // Excel strips it in Range.Formula read-back, so the exact-formula
        // postcondition could never pass and the build aborted next stage.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"دیتابیس فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}]," +
            "\"rows\":[{\"item\":\"الف\",\"total\":100,\"status\":\"تکمیل\"}]}]}",
            out errors);
        check(spec != null, "bughunt1637: totals spec parses");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            var totals = plan.Stages.FirstOrDefault(s =>
                s.Id.StartsWith("ds-totals-") &&
                ((string)s.Args["formula"] ?? "").Contains("SUMIFS"));
            string formula = totals == null ? "" : (string)totals.Args["formula"];
            check(totals != null && !formula.Contains("فروش") &&
                  formula.Contains("<>برگشتی"),
                "bughunt1637: own-sheet totals SUMIFS has no sheet qualifier");
        }

        // Criteria literals starting with an operator are exact-match text.
        string countIf = FormulaCatalog.CountIf("Data", "A", 5, 204, ">5");
        check(countIf.Contains("SUMPRODUCT") && countIf.Contains("=\">5\""),
            "bughunt1637: countif literal >5 is exact-match criteria");
        var criteria = new List<KeyValuePair<string, string>>
            { new KeyValuePair<string, string>("A", "=x") };
        string sumIfs = FormulaCatalog.SumIfsLocal("B", 5, 204, criteria);
        check(sumIfs.Contains("SUMPRODUCT") && sumIfs.Contains("=\"=x\""),
            "bughunt1637: sumifs literal =x is exact-match criteria");
        var exclusion = new List<KeyValuePair<string, string>>
            { new KeyValuePair<string, string>("A", FormulaCatalog.Exclude("لغو")) };
        check(FormulaCatalog.SumIfsLocal("B", 5, 204, exclusion)
                .Contains("\"<>لغو\""),
            "bughunt1637: exclusion criteria unchanged");

        // ToolArguments keeps date-looking text literal.
        var args = ToolArguments.Parse(
            "{\"sheet\":\"2024-01-01\",\"value\":\"2024-01-01\"}");
        check(args.Get("sheet", "") == "2024-01-01" &&
              args.Token("value") != null &&
              args.Token("value").Type == JTokenType.String,
            "bughunt1637: tool arguments keep ISO date text literal");

        // Find/replace and validation lists refuse leading '-'.
        check(Throws(() => OfficeWriteSafety.ValidateExcelFindReplace("a", "-2+3")),
            "bughunt1637: excel find_replace refuses leading -");
        check(Throws(() => OfficeWriteSafety.ValidateValidationListSource("-a,b")),
            "bughunt1637: validation list refuses leading -");
        // Apostrophe sheet names are legal validation sources.
        check(!Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "='O''Brien'!$B$5:$B$204")),
            "bughunt1637: validation source allows apostrophe sheet name");
        check(!Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "='Sales (2024)'!$B$5:$B$204")),
            "bughunt1637: validation source allows paren sheet name");

        // Minutes signature placeholders are listed.
        var minutes = WordLane.PlanMinutes(JObject.Parse(
            "{\"language\":\"fa\",\"chair\":\"احمد\",\"recorder\":\"محمود\"," +
            "\"agenda\":[\"بودجه\"]}"));
        check(minutes.Placeholders.Contains("[امضا]"),
            "bughunt1637: minutes list signature placeholder");

        // Bidi-override spoofing refused in compiled documents.
        check(Throws(() => DocumentCompiler.CompileWordParagraphs(
                JArray.Parse("[{\"text\":\"Report \\u202efdp.exe\",\"role\":\"body\"}]"),
                false)),
            "bughunt1637: document compiler refuses U+202E");
        check(Throws(() => DocumentCompiler.CompileDeck(
                JArray.Parse("[{\"title\":\"\\u2066x\",\"body\":\"y\"}]"), 1)),
            "bughunt1637: deck compiler refuses U+2066");

        // Nested unterminated isolates are all closed; FSI recognised.
        string nested = BidiText.IsolateLtr("\u2066abc\u2066def");
        check(nested.EndsWith("\u2069\u2069", StringComparison.Ordinal),
            "bughunt1637: nested isolates each get a PDI");
        string fsi = BidiText.IsolateLtr("\u2068abc\u2069");
        check(fsi.Contains("\u2068abc\u2069"),
            "bughunt1637: FSI span kept with its PDI");

        // Banding validation checks every flag, not just the first.
        check(Throws(() => PowerPointFidelity.ValidateBandingArgs(
                JObject.Parse("{\"horizontal\":true,\"vertical\":\"yes\"}"))),
            "bughunt1637: banding invalid later flag refused");
        // Plain dash text is not a formula and stays legal.
        check(!Throws(() => OfficeWriteSafety.ValidateExcelFindReplace(
                "a", "- متن")),
            "bughunt1637: find_replace plain dash text allowed");
        check(!Throws(() => PowerPointFidelity.ValidateBandingArgs(
                JObject.Parse("{\"horizontal\":true,\"vertical\":false}"))),
            "bughunt1637: banding valid flags accepted");
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }
}
