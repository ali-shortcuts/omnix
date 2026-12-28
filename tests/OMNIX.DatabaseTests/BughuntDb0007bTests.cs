using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base fbe44f8, cycle
// 2026-12-25 00:07 Kabul): quoted sheet names that look like a
// blocked function call ('Register (2024)'!A1) or a path (3D
// 'Jan:Dec'!A1) were refused by ValidateExcelFormula.
internal static class BughuntDb0007bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch { return true; }
    }

    private static bool Ok(string formula)
    {
        return !Throws(() =>
            OfficeWriteSafety.ValidateExcelFormula(formula));
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        QuotedSheetNames();
        ValidationSheetNames();
        PaddedCriteria();
        JalaliDigitSummary();
        HamzaLessApproval();
        AutoFromTextValue();
        TargetingLocalizedIndex();
        HyperlinkCapture();
        SourceContracts();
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

    private static void TargetingLocalizedIndex()
    {
        var slide = WriteTargeting.Derive("PowerPoint",
            ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"shape.text\",\"args\":{\"slide\":\"۲\",\"shape\":\"Title\"}}");
        Check(slide.Label.StartsWith("Slide 2") &&
              slide.Citations.Count > 0,
            "bughunt-db0007b: Persian-digit slide target labelled",
            slide.Label);
        var slideFloat = WriteTargeting.Derive("PowerPoint",
            ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"shape.text\",\"args\":{\"slide\":\"2.0\"}}");
        Check(slideFloat.Label == "Slide 2",
            "bughunt-db0007b: integral-float slide target labelled",
            slideFloat.Label);
        var para = WriteTargeting.Derive("Word",
            ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"paragraph.write\",\"args\":{\"paragraph\":\"۲\"}}");
        Check(para.Label == "¶2" && para.Citations.Count > 0,
            "bughunt-db0007b: Persian-digit paragraph target labelled",
            para.Label);
    }

    private static void HyperlinkCapture()
    {
        Check(PowerPointFidelity.HyperlinkCaptureAddress(0, "", "") == "",
            "bughunt-db0007b: no click action captures empty");
        Check(PowerPointFidelity.HyperlinkCaptureAddress(
                7, "https://example.com", "") == "https://example.com",
            "bughunt-db0007b: plain external hyperlink captures url");
        Check(PowerPointFidelity.HyperlinkCaptureAddress(
                7, "", "Slide2") == null,
            "bughunt-db0007b: internal hyperlink not reversible");
        Check(PowerPointFidelity.HyperlinkCaptureAddress(1, "", "") == null &&
              PowerPointFidelity.HyperlinkCaptureAddress(9, "", "") == null,
            "bughunt-db0007b: go-to/program action not reversible");
    }

    private static void SourceContracts()
    {
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(ppt.Contains("layoutMatches == 1") &&
              ppt.Contains("HyperlinkCaptureAddress"),
            "bughunt-db0007b: duplicate layout + hyperlink capture guards");
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        int probes = word.Split(new[] { "WordRangeUnrestorable(" },
            StringSplitOptions.None).Length - 1;
        Check(probes >= 4 && word.Contains("range.Footnotes.Count") &&
              word.Contains("range.ContentControls.Count"),
            "bughunt-db0007b: shared Word unrestorable probe used",
            probes.ToString());
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        Check(engine.Contains("range.Comments.Count") &&
              engine.Contains("range.ContentControls.Count"),
            "bughunt-db0007b: header/footer blocker widened");
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static string AllArgs(CompiledDatabasePlan plan)
    {
        return string.Join("\n", plan.Stages.Select(
            st => st.Args == null ? "" : st.Args.ToString()));
    }

    private static void ValidationSheetNames()
    {
        foreach (string bad in new[]
            { "='History'!$A$1:$A$9", "='Bad*Name'!$A$1:$A$9",
              "='Bad:Name'!$A$1:$A$9",
              "=" + new string('A', 32) + "!$A$1:$A$9" })
            Check(Throws(() =>
                    OfficeWriteSafety.ValidateValidationListSource(bad)),
                "bughunt-db0007b: validation impossible sheet refused",
                bad);
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateValidationListSource(
                    "='O''Brien'!$B$5:$B$204")),
            "bughunt-db0007b: validation apostrophe sheet still ok");
    }

    private static void PaddedCriteria()
    {
        var spec = Parse(
            "{\"title\":\"حاضری\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"att\",\"sheet\":\"حاضری\",\"title\":\"حاضری\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"حاضر\",\"غایب\"]}]," +
            "\"rows\":[{\"status\":\"حاضر\"},{\"status\":\"حاضر\"}]}]," +
            "\"summary\":{\"metrics\":[{\"label\":\"حاضرها\",\"entity\":\"att\"," +
            "\"field\":\"status\",\"aggregate\":\"countif\"," +
            "\"criteria\":\" حاضر \"}]}}",
            "bughunt-db0007b: padded criteria spec parses");
        if (spec == null) return;
        string args = AllArgs(DatabaseCompiler.Compile(spec));
        Check(args.Contains("\"حاضر\"") && !args.Contains("\" حاضر \""),
            "bughunt-db0007b: padded criteria compiled trimmed", args);
    }

    private static void JalaliDigitSummary()
    {
        var spec = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}" +
            ",{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"day\":\"1403/07/15\",\"amount\":500}]}]," +
            "\"summary\":{\"metrics\":[{\"label\":\"فروش روز\",\"entity\":\"sales\"," +
            "\"field\":\"day\",\"sumField\":\"amount\",\"aggregate\":\"sumif\"," +
            "\"criteria\":\"1403/07/15\"}]}}",
            "bughunt-db0007b: jalali sumif spec parses");
        if (spec == null) return;
        string args = AllArgs(DatabaseCompiler.Compile(spec));
        Check(args.Contains("SUBSTITUTE(") && args.Contains("۰") &&
              args.Contains("٠") && args.Contains("０"),
            "bughunt-db0007b: jalali summary canonicalises digits",
            args);
    }

    private static void HamzaLessApproval()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
                { "تایید شده", "تایید نشده", "در انتظار" }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("تایید نشده") &&
              excluded.Contains("در انتظار"),
            "bughunt-db0007b: hamza-less تایید نشده + pending excluded",
            string.Join("/", excluded));
    }

    private static void AutoFromTextValue()
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"products\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}" +
            ",{\"key\":\"sell_price\",\"label\":\"قیمت\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"sell_price\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"product\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"products\",\"field\":\"name\"}}" +
            ",{\"key\":\"rate\",\"label\":\"نرخ\",\"type\":\"money\",\"total\":true," +
            "\"autoFrom\":{\"entity\":\"products\",\"matchField\":\"name\"," +
            "\"valueField\":\"name\"}}]," +
            "\"rows\":[{\"product\":\"برنج\"}]}]}",
            out errors);
        Check(spec == null && errors.Any(e => e.Contains("valueField")),
            "bughunt-db0007b: autoFrom text valueField refused",
            string.Join("; ", errors));
    }

    private static void QuotedSheetNames()
    {
        // Legal in-workbook sheet names that read as blocked calls.
        Check(Ok("='Register (2024)'!A1"),
            "bughunt-db0007b: Register (2024) sheet allowed");
        Check(Ok("='Image (old)'!B2"),
            "bughunt-db0007b: Image (old) sheet allowed");
        Check(Ok("=SUM('Call (log)'!A1:A9)"),
            "bughunt-db0007b: Call (log) sheet allowed");
        // 3D reference across sheets is in-workbook.
        Check(Ok("=SUM('Jan:Dec'!A1)"),
            "bughunt-db0007b: 3D sheet range allowed");
        // Apostrophe sheet still allowed.
        Check(Ok("='O''Brien'!A1"),
            "bughunt-db0007b: apostrophe sheet allowed");
        // External / path / DDE quoted names stay refused.
        Check(!Ok("='C:\\dir\\[Book.xlsx]Sheet'!A1"),
            "bughunt-db0007b: external path sheet refused");
        Check(!Ok("='[Book.xlsx]Sheet'!A1"),
            "bughunt-db0007b: external book sheet refused");
        Check(!Ok("='prog|topic'!item"),
            "bughunt-db0007b: DDE topic refused");
        // A legal sheet name cannot smuggle a blocked call after it.
        Check(!Ok("='Register (2024)'!A1+WEBSERVICE(\"http://x\")"),
            "bughunt-db0007b: blocked call after sheet refused");
        Check(!Ok("=WEBSERVICE(\"http://x\")"),
            "bughunt-db0007b: blocked call refused");
        // Apostrophes inside string literals hide nothing.
        Check(!Ok("=\"x'\"&WEBSERVICE(\"http://x\")&\"'y\""),
            "bughunt-db0007b: literal apostrophes hide no call");
        // Validation source on such a sheet is allowed too.
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateValidationListSource(
                    "='Register (2024)'!$B$5:$B$204")),
            "bughunt-db0007b: validation Register sheet allowed");
    }
}
