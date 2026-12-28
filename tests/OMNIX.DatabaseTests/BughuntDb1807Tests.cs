using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

// Database/Word/PPT bug-hunt regressions (base aeb36a9, cycle
// 2026-12-24 18:07 Kabul). COM-bound fixes are source contracts,
// as in previous shards.
internal static class BughuntDb1807Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        NonNumericTotal();
        TransitiveIdTotals();
        PptFontColourWhitespace();
    }

    private static void NonNumericTotal()
    {
        // total:true on text/date/jalali-date/choice/phone was
        // silently dropped by the compiler (Total && IsNumeric):
        // the model asked for a totals row, the sheet had none,
        // and no repair error ever named the mistake. id/percent
        // totals already refuse; non-numeric must too.
        foreach (string type in new[]
                 { "text", "jalali-date", "phone", "choice" })
        {
            string extra = type == "choice"
                ? @",""choices"":[""نقد"",""قرضی""]" : "";
            List<string> errors;
            var bad = DatabaseSpecParser.Parse(
                @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
                @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
                @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
                @"{""key"":""x"",""label"":""ستون"",""type"":""" + type +
                @""",""total"":true" + extra + @"}," +
                @"{""key"":""amount"",""label"":""مبلغ"",""type"":""money"",""total"":true}]," +
                @"""rows"":[]}]}",
                out errors);
            Check(bad == null && errors.Any(e => e.Contains("total")),
                "bughunt-db1807: total:true on " + type + " refused",
                string.Join("; ", errors));
        }
        // Gregorian date in an English spec.
        List<string> enErrors;
        var badDate = DatabaseSpecParser.Parse(
            @"{""title"":""Sales"",""language"":""en"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""Sales"",""title"":""Sales"",""fields"":[" +
            @"{""key"":""id"",""label"":""No"",""type"":""id""}," +
            @"{""key"":""day"",""label"":""Day"",""type"":""date"",""total"":true}]," +
            @"""rows"":[]}]}",
            out enErrors);
        Check(badDate == null && enErrors.Any(e => e.Contains("total")),
            "bughunt-db1807: total:true on date refused",
            string.Join("; ", enErrors));
    }

    private static void TransitiveIdTotals()
    {
        // Direct {id} formula totals refuse, but a two-hop chain
        // (seq={id}*1, doubled={seq}*2, total:true) summed the
        // row-number sequence over the whole capacity, and a
        // summary sum/average/sumif over an id-derived formula
        // did the same (only the id field itself was guarded).
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""seq"",""label"":""ردیف"",""type"":""formula"",""formula"":""{id}*1""}," +
            @"{""key"":""doubled"",""label"":""دوبرابر"",""type"":""formula""," +
            @"""formula"":""{seq}*2"",""total"":true}],""rows"":[]}]}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("row-number")),
            "bughunt-db1807: transitive id formula total refused",
            string.Join("; ", errors));

        foreach (string metric in new[]
        {
            @"{""label"":""مجموع ردیف"",""entity"":""sales"",""field"":""seq"",""aggregate"":""sum""}",
            @"{""label"":""اوسط ردیف"",""entity"":""sales"",""field"":""seq"",""aggregate"":""average""}",
            @"{""label"":""مجموع نقد"",""entity"":""sales"",""field"":""kind""," +
            @"""criteria"":""نقد"",""sumField"":""seq"",""aggregate"":""sumif""}"
        })
        {
            var badMetric = DatabaseSpecParser.Parse(
                @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
                @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
                @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
                @"{""key"":""kind"",""label"":""نوع"",""type"":""choice""," +
                @"""choices"":[""نقد"",""قرضی""]}," +
                @"{""key"":""seq"",""label"":""ردیف"",""type"":""formula"",""formula"":""{id}*1""}]," +
                @"""rows"":[]}],""summary"":{""sheet"":""گزارش"",""title"":""گزارش""," +
                @"""metrics"":[" + metric + @"]}}",
                out errors);
            Check(badMetric == null &&
                  errors.Any(e => e.Contains("row-number")),
                "bughunt-db1807: summary over id-derived formula refused",
                string.Join("; ", errors));
        }

        // A formula over real quantities still totals fine.
        var good = DatabaseSpecParser.Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""qty"",""label"":""مقدار"",""type"":""number""}," +
            @"{""key"":""rate"",""label"":""نرخ"",""type"":""money""}," +
            @"{""key"":""total"",""label"":""مجموع"",""type"":""formula""," +
            @"""formula"":""{qty}*{rate}"",""total"":true}],""rows"":[]}]}",
            out errors);
        Check(good != null,
            "bughunt-db1807: real formula total still parses",
            string.Join("; ", errors));
    }

    private static void PptFontColourWhitespace()
    {
        // text.font name " B Nazanin " / "   ": apply wrote the
        // raw string, the journal expected the raw string, and
        // PowerPoint's read-back (trimmed / old font kept) never
        // matched — Reject dead on an untouched change, and a
        // whitespace-only name entered the guard as a change.
        // Colours the same: " #FF0000 " threw in ColorOle at
        // apply while the guard expected the spaced hex.
        var before = new OMNIX.Core.Tools.JournalPptShapeState
        { FontName = "Calibri", FontNameComplexScript = "Calibri" };
        var after = PowerPointFidelity.ExpectedShapeAfter(before,
            "text.font",
            JObject.Parse(@"{""name"":""  B Nazanin  ""}"));
        Check(after.FontName == "B Nazanin" &&
              after.FontNameComplexScript == "B Nazanin",
            "bughunt-db1807: font name expectation is trimmed",
            after.FontName);
        var blankFields = PowerPointFidelity.ShapeChangedFields(
            "text.font", JObject.Parse(@"{""name"":""   ""}"));
        Check(!blankFields.Contains("FontName"),
            "bughunt-db1807: whitespace font name is no change");
        var blankAfter = PowerPointFidelity.ExpectedShapeAfter(before,
            "text.font", JObject.Parse(@"{""name"":""   ""}"));
        Check(blankAfter.FontName == "Calibri",
            "bughunt-db1807: whitespace font name keeps before");

        var colourAfter = PowerPointFidelity.ExpectedShapeAfter(before,
            "shape.format",
            JObject.Parse(@"{""fillColor"":"" #FF0000 ""}"));
        Check(colourAfter.FillColorOle == "#FF0000",
            "bughunt-db1807: fill colour expectation is trimmed",
            colourAfter.FillColorOle);
        var colourFields = PowerPointFidelity.ShapeChangedFields(
            "shape.format", JObject.Parse(@"{""fillColor"":""  ""}"));
        Check(colourFields.Count == 0,
            "bughunt-db1807: whitespace colour is no change");
        var fontColourAfter = PowerPointFidelity.ExpectedShapeAfter(
            before, "text.font",
            JObject.Parse(@"{""color"":"" #00FF00 ""}"));
        Check(fontColourAfter.FontColorOle == "#00FF00",
            "bughunt-db1807: font colour expectation is trimmed",
            fontColourAfter.FontColorOle);
        var cellAfter = PowerPointFidelity.ExpectedShapeAfter(before,
            "table.cell_format",
            JObject.Parse(@"{""fillColor"":"" #0000FF ""," +
                          @"""fontColor"":"" #111111 ""}"));
        Check(cellAfter.FillColorOle == "#0000FF" &&
              cellAfter.FontColorOle == "#111111",
            "bughunt-db1807: cell colours expectation trimmed");

        // Apply side must write the same trimmed values.
        string ext = File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        Check(ext.Contains(
                  "string n=CapabilityArgs.S(a,\"name\",\"\").Trim();float? size="),
            "bughunt-db1807: text.font apply trims the name");
        string engine = File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains(
                  "CapabilityArgs.S(a,\"fillColor\",\"\").Trim()"),
            "bughunt-db1807: shape.format apply trims colours");
    }
}
