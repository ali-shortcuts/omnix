using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base ca0d62b, cycle
// 2026-12-24 14:37 Kabul). COM-bound fixes are source contracts,
// as in previous shards.
internal static class BughuntDb1437Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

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
        SummaryZeroAndDate();
        MoneyDecimalsTransitive();
        WordInvisibleRequired();
        WordFindReplace();
        PptInvalidArgs();
        PptNullAndLegend();
        ExcelTransposeDestination();
    }

    private static void SummaryZeroAndDate()
    {
        // COUNTIF(range,"0") also matches every blank capacity
        // row in Excel, so a zero count read 19 where the mirror
        // expected 1; a Gregorian date criteria compared the
        // stored serial to the text "2024-01-01" and summed 0
        // where the mirror expected 10.
        var spec = Parse(
            @"{""title"":""فروش"",""language"":""fa"",""capacity"":20,""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""paid"",""label"":""پرداخت"",""type"":""money""}," +
            @"{""key"":""amount"",""label"":""مبلغ"",""type"":""money""}," +
            @"{""key"":""day"",""label"":""تاریخ میلادی"",""type"":""date""}]," +
            @"""rows"":[{""paid"":0,""amount"":5,""day"":""2024-01-01""}," +
            @"{""paid"":100,""amount"":7,""day"":""2024-01-02""}]}]," +
            @"""summary"":{""sheet"":""گزارش"",""title"":""گزارش"",""metrics"":[" +
            @"{""label"":""ناپرداخت"",""entity"":""sales"",""field"":""paid""," +
            @"""criteria"":""0"",""aggregate"":""countif""}," +
            @"{""label"":""مبلغ روز اول"",""entity"":""sales"",""field"":""day""," +
            @"""criteria"":""2024-01-01"",""sumField"":""amount"",""aggregate"":""sumif""}]}}",
            "bughunt-db1437: zero/date summary spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        string rows = summary == null ? "" : summary.Args["rows"].ToString();
        Check(rows.Contains("ISNUMBER(") && !rows.Contains("COUNTIF("),
            "bughunt-db1437: zero countif guards blank capacity rows", rows);
        Check(rows.Contains("DATE(2024,1,1)"),
            "bughunt-db1437: date sumif compares serial to DATE()", rows);
        var checks = summary == null
            ? new List<JObject>()
            : summary.Checks.OfType<JObject>()
                .Where(c => (string)c["kind"] == "formula").ToList();
        Check(checks.Count == 2 &&
              (double)checks[0]["value"] == 1 &&
              (double)checks[1]["value"] == 5,
            "bughunt-db1437: zero/date expected values 1 and 5",
            string.Join(";", checks.Select(c => c.ToString())));
    }

    private static void MoneyDecimalsTransitive()
    {
        // USD lived two hops away (rate -> subtotal -> balance):
        // MoneyDecimals scanned only direct dependency labels, so
        // balance rounded to whole units (10.50 became 11).
        var spec = Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""qty"",""label"":""تعداد"",""type"":""number""}," +
            @"{""key"":""rate"",""label"":""نرخ (دالر)"",""type"":""money""}," +
            @"{""key"":""subtotal"",""label"":""مجموع فرعی"",""type"":""formula""," +
            @"""formula"":""{qty}*{rate}""}," +
            @"{""key"":""paid"",""label"":""پرداخت‌شده"",""type"":""money""}," +
            @"{""key"":""balance"",""label"":""باقی‌مانده"",""type"":""formula""," +
            @"""formula"":""{subtotal}-{paid}""}]," +
            @"""rows"":[{""qty"":1,""rate"":10.5,""paid"":0}]}]}",
            "bughunt-db1437: chained USD spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        int? decimals = AccountingSemantics.MoneyDecimals(
            sales, sales.Field("balance"));
        Check(decimals == 2,
            "bughunt-db1437: balance inherits USD cents transitively",
            decimals == null ? "null" : decimals.Value.ToString());
        double value;
        Check(DatabaseCompiler.TryEvaluateFormula(spec, sales,
                  sales.Field("balance"), sales.Rows[0], out value) &&
              value == 10.5,
            "bughunt-db1437: USD balance evaluates 10.5 not 11",
            value.ToString());
    }

    private static void WordInvisibleRequired()
    {
        // Trim() leaves ZWNJ/ZWSP/BOM: an invisible-only subject
        // or body passed "required" and built an official letter
        // with no visible subject. Interior ZWNJ stays legal.
        Check(Throws(() => WordLane.CleanField(
                  "\u200C\u200B", "subject", 100, true)),
            "bughunt-db1437: invisible-only required field refused");
        Check(WordLane.CleanField("می‌شود", "subject", 100, true) ==
              "می‌شود",
            "bughunt-db1437: interior ZWNJ still legal");
        Check(Throws(() => WordLane.PlanLetter(new JObject
              {
                  ["subject"] = "\u200C",
                  ["body"] = "متن"
              })),
            "bughunt-db1437: invisible letter subject refused");
        Check(Throws(() => WordLane.PlanLetter(new JObject
              {
                  ["subject"] = "موضوع",
                  ["body"] = "\u200C\u2060"
              })),
            "bughunt-db1437: invisible letter body refused");
        // paragraph.write's own validator was weaker than
        // CleanField: LRM/RLM/BOM/ALM and unpaired surrogates
        // passed. COM-bound file: source contract.
        string writer = File.ReadAllText(
            "src/OMNIX.Core/Tools/WordParagraphWriter.cs");
        Check(writer.Contains("IsBidiSpoof") &&
              writer.Contains("IsHighSurrogate"),
            "bughunt-db1437: paragraph.write rejects marks/surrogates");
    }

    private static void WordFindReplace()
    {
        // Identical find/replace with case-insensitive casing
        // variants DOES change text (Cat -> cat): the reason
        // claimed "no change". ^^ is the sanctioned literal
        // caret and must simulate as one ^ match.
        var casing = WordReview.SimulateFindReplace(
            "Cat cat", "cat", "cat", false, false);
        Check(casing.MatchCount == 2 &&
              casing.AfterText == "cat cat" &&
              casing.NotReversibleReason != null &&
              casing.NotReversibleReason.Contains("casing"),
            "bughunt-db1437: identical casing variant is a change",
            casing.NotReversibleReason);
        var same = WordReview.SimulateFindReplace(
            "cat cat", "cat", "cat", false, false);
        Check(same.NotReversibleReason != null &&
              same.NotReversibleReason.Contains("identical"),
            "bughunt-db1437: truly identical stays no-change",
            same.NotReversibleReason);
        var caret = WordReview.SimulateFindReplace(
            "a^b", "^^", "x", true, false);
        Check(caret.MatchCount == 1 && caret.AfterText == "axb" &&
              caret.MatchCountReliable && caret.Reversible,
            "bughunt-db1437: ^^ simulates literal caret",
            caret.MatchCount + " " + caret.AfterText + " " +
            caret.NotReversibleReason);
    }

    private static void PptInvalidArgs()
    {
        // Present-but-invalid merge/direction args silently
        // defaulted: startRow "abc"/{}/1.5 merged from row 1,
        // direction [] applied auto. Only missing/null defaults.
        Check(Throws(() => PowerPointFidelity.ValidateMergeRectangle(
                  JObject.Parse(
                      @"{""startRow"":""abc"",""endRow"":2,""endColumn"":2}"))),
            "bughunt-db1437: merge startRow text refused");
        Check(Throws(() => PowerPointFidelity.ValidateMergeRectangle(
                  JObject.Parse(
                      @"{""startRow"":{},""endRow"":2,""endColumn"":2}"))),
            "bughunt-db1437: merge startRow object refused");
        Check(Throws(() => PowerPointFidelity.ValidateMergeRectangle(
                  JObject.Parse(
                      @"{""startRow"":1.5,""endRow"":2,""endColumn"":2}"))),
            "bughunt-db1437: merge startRow fraction refused");
        var rect = PowerPointFidelity.ValidateMergeRectangle(
            JObject.Parse(@"{""startRow"":""۲"",""endRow"":3,""endColumn"":2}"));
        Check(rect[0] == 2 && rect[2] == 3,
            "bughunt-db1437: merge Persian-digit index still works");
        Check(Throws(() => PowerPointFidelity.DirectionArg(
                  JObject.Parse(@"{""direction"":[]}"))),
            "bughunt-db1437: direction array refused");
        Check(PowerPointFidelity.DirectionArg(new JObject()) == "auto" &&
              PowerPointFidelity.DirectionArg(
                  JObject.Parse(@"{""direction"":null}")) == "auto",
            "bughunt-db1437: direction missing/null still auto");
    }

    private static void PptNullAndLegend()
    {
        // JSON null means omitted everywhere else; banding/crop
        // threw on it. A whitespace legend position entered the
        // journal changed-fields while expected-after ignored
        // it, so Reject guarded a field never changed.
        bool bandingOk = true;
        try
        {
            PowerPointFidelity.ValidateBandingArgs(JObject.Parse(
                @"{""horizontal"":true,""vertical"":null}"));
        }
        catch (ArgumentException) { bandingOk = false; }
        Check(bandingOk, "bughunt-db1437: banding null flag omitted");
        bool cropOk = true;
        try
        {
            PowerPointFidelity.ValidateCropArgs(JObject.Parse(
                @"{""left"":10,""right"":null}"));
        }
        catch (ArgumentException) { cropOk = false; }
        Check(cropOk, "bughunt-db1437: crop null side omitted");
        var fields = PowerPointFidelity.ShapeChangedFields(
            "chart.legend", JObject.Parse(@"{""position"":""   ""}"));
        Check(fields.Count == 0,
            "bughunt-db1437: whitespace legend position changes nothing",
            string.Join(",", fields));
    }

    private static void ExcelTransposeDestination()
    {
        // Preview reads empty/whitespace destinationSheet as the
        // source sheet; apply fell through to the ACTIVE sheet
        // and overwrote it. Preview half is public; the COM
        // apply fallback is a source contract.
        var plan = ExcelCapabilityPlan.Validate("range.transpose",
            JObject.Parse(
                @"{""sheet"":""Data"",""address"":""A1:B2""," +
                @"""destinationSheet"":""   "",""destinationAddress"":""D1:E2""}"));
        Check(plan.PreviewEn.Contains("Data!D1:E2"),
            "bughunt-db1437: transpose preview promises source sheet",
            plan.PreviewEn);
        string apply = File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityExcel.cs");
        Check(apply.Contains("IsNullOrWhiteSpace(destinationSheet)"),
            "bughunt-db1437: transpose apply falls back to source sheet");
    }
}
