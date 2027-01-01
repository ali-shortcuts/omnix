using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Golden tests for the deterministic design system (DesignSystem.cs) and its
// application into compiled plans, fa + en. Pure logic, no Office required.
internal static class DesignTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    public static void Run(Action<bool, string, string> check, Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        ContrastTests();
        DecisionTests();
        PersianPlanTests();
        EnglishPlanTests();
        WordPptTests();
        ConsumptionTests();
    }

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    // Cycle8/13: header/title/totals-style/summary styling
    // ride ds-hdr ranges stages batched across sheets; look
    // the exact item up by its own sheet + address (items
    // name their sheet; a single-sheet stage's items fall
    // back to the stage sheet).
    private static JObject DesignItem(
        CompiledDatabasePlan plan, string sheet, string address)
    {
        foreach (var stage in plan.Stages.Where(s =>
                     s.Id.StartsWith("ds-hdr-",
                         StringComparison.Ordinal)))
        {
            var ranges = stage.Args["ranges"] as JArray;
            if (ranges == null) continue;
            foreach (var item in ranges.OfType<JObject>())
                if ((string)item["address"] == address &&
                    ((string)item["sheet"] ??
                     (string)stage.Args["sheet"]) == sheet)
                    return item;
        }
        return null;
    }

    private static void ContrastTests()
    {
        // WCAG 2.2 AA: normal text >= 4.5:1, computed not eyeballed.
        var pairs = new[]
        {
            Tuple.Create(DesignSystem.AccentInk, DesignSystem.Accent, "header white on accent"),
            Tuple.Create(DesignSystem.Ink, DesignSystem.Paper, "ink on paper"),
            Tuple.Create(DesignSystem.Ink, DesignSystem.BandFill, "ink on band"),
            Tuple.Create(DesignSystem.Ink, DesignSystem.DerivedFill, "ink on derived"),
            Tuple.Create(DesignSystem.Ink, DesignSystem.AccentTint, "ink on totals tint"),
            Tuple.Create(DesignSystem.Accent, DesignSystem.AccentTint, "title accent on tint"),
            Tuple.Create(DesignSystem.Muted, DesignSystem.Paper, "muted on paper"),
            Tuple.Create(DesignSystem.SuccessText, DesignSystem.SuccessFill, "success pair"),
            Tuple.Create(DesignSystem.WarningText, DesignSystem.WarningFill, "warning pair"),
            Tuple.Create(DesignSystem.DangerText, DesignSystem.DangerFill, "danger pair"),
            Tuple.Create(DesignSystem.TabSummary, DesignSystem.Paper, "summary tab"),
            Tuple.Create(DesignSystem.TabReference, DesignSystem.Paper, "reference tab"),
            Tuple.Create(DesignSystem.TabData, DesignSystem.Paper, "data tab")
        };
        foreach (var pair in pairs)
        {
            double ratio = DesignSystem.ContrastRatio(pair.Item1, pair.Item2);
            Check(ratio >= 4.5, "design contrast AA: " + pair.Item3,
                ratio.ToString("0.00") + ":1");
        }
        Check(Math.Abs(DesignSystem.ContrastRatio("#000000", "#FFFFFF") - 21.0) < 0.01,
            "design contrast: black/white is 21:1");
        Check(Math.Abs(DesignSystem.ContrastRatio(DesignSystem.Accent, DesignSystem.Accent) - 1.0) < 0.001,
            "design contrast: same colour is 1:1");
    }

    private static DbField Field(string key, string label, string type)
    {
        return new DbField { Key = key, Label = label, Type = type };
    }

    private static void DecisionTests()
    {
        // Alignment: text follows reading direction, money/numbers right in
        // both languages, codes/dates/choices centred.
        Eq("right", DesignSystem.AlignmentFor(Field("name", "نام", "text"), true), "design align: fa text right");
        Eq("left", DesignSystem.AlignmentFor(Field("name", "Name", "text"), false), "design align: en text left");
        Eq("right", DesignSystem.AlignmentFor(Field("fee", "فیس", "money"), true), "design align: fa money right");
        Eq("right", DesignSystem.AlignmentFor(Field("fee", "Fee", "money"), false), "design align: en money right");
        Eq("right", DesignSystem.AlignmentFor(Field("qty", "Qty", "number"), false), "design align: number right");
        Eq("center", DesignSystem.AlignmentFor(Field("id", "کد", "id"), true), "design align: id centre");
        Eq("center", DesignSystem.AlignmentFor(Field("phone", "تلفن", "phone"), true), "design align: phone centre");
        Eq("center", DesignSystem.AlignmentFor(Field("d", "تاریخ", "jalali-date"), true), "design align: jalali centre");
        Eq("center", DesignSystem.AlignmentFor(Field("s", "حالت", "choice"), true), "design align: choice centre");

        // Widths by type.
        Eq(8.0, DesignSystem.WidthFor(Field("id", "ID", "id")), "design width: id");
        Eq(16.0, DesignSystem.WidthFor(Field("phone", "Phone", "phone")), "design width: phone");
        Eq(13.0, DesignSystem.WidthFor(Field("d", "Date", "jalali-date")), "design width: date");
        Eq(18.0, DesignSystem.WidthFor(Field("fee", "Fee", "money")), "design width: money");
        Eq(26.0, DesignSystem.WidthFor(Field("name", "نام", "text")), "design width: name wide");
        Eq(36.0, DesignSystem.WidthFor(Field("address", "آدرس", "text")), "design width: address widest");
        Check(DesignSystem.WrapFor(Field("address", "آدرس", "text")), "design wrap: address wraps");
        Check(!DesignSystem.WrapFor(Field("name", "نام", "text")), "design wrap: name does not wrap");

        // Number formats: AFN whole, red parentheses negatives, decimals only
        // for measured quantities, percent as fraction, phone/date as text.
        var fa = new DatabaseSpec { Language = "fa" };
        var en = new DatabaseSpec { Language = "en" };
        Eq(DesignSystem.MoneyFormatFa, DesignSystem.NumberFormatFor(fa, Field("fee", "فیس", "money")),
            "design format: fa money");
        Check(DesignSystem.MoneyFormatFa.Contains("#,##0") && DesignSystem.MoneyFormatFa.Contains("[Red]("),
            "design format: money thousands + red parentheses");
        Eq(DesignSystem.MoneyFormatEn, DesignSystem.NumberFormatFor(en, Field("fee", "Fee", "money")),
            "design format: en money");
        Eq(DesignSystem.DecimalFormat, DesignSystem.NumberFormatFor(fa, Field("grams", "وزن (گرام)", "number")),
            "design format: gold grams decimal");
        Eq(DesignSystem.PercentFormat, DesignSystem.NumberFormatFor(en, Field("rate", "Rate %", "number")),
            "design format: percent");
        // qty/مقدار is a measured quantity (decimal, db0537); a
        // plain count is the integer fixture.
        Eq(DesignSystem.IntegerFormat, DesignSystem.NumberFormatFor(en, Field("score", "Score", "number")),
            "design format: plain number integer");
        // Quantities can be fractional (2.5 kg stock): qty keeps
        // decimals instead of rounding the display to a whole unit.
        Eq(DesignSystem.DecimalFormat, DesignSystem.NumberFormatFor(en, Field("qty", "Qty", "number")),
            "design format: qty quantity decimal");
        Eq("@", DesignSystem.NumberFormatFor(fa, Field("phone", "تلفن", "phone")),
            "design format: phone text");
        Eq("@", DesignSystem.NumberFormatFor(fa, Field("d", "تاریخ", "jalali-date")),
            "design format: jalali text");

        // Print orientation by table width; freeze by column count.
        Eq("portrait", DesignSystem.OrientationFor(new[]
            { Field("name", "Name", "text"), Field("fee", "Fee", "money") }),
            "design print: narrow portrait");
        Eq("landscape", DesignSystem.OrientationFor(Enumerable.Range(0, 9)
            .Select(i => Field("f" + i, "F" + i, "text"))),
            "design print: wide landscape");
        Eq("A5", DesignSystem.FreezeAddress(4), "design freeze: narrow A5");
        Eq("B5", DesignSystem.FreezeAddress(9), "design freeze: wide B5");

        Eq(DesignSystem.TabData, DesignSystem.TabColorFor("data"), "design tab: data");
        Eq(DesignSystem.TabSummary, DesignSystem.TabColorFor("summary"), "design tab: summary");
        Eq(DesignSystem.TabReference, DesignSystem.TabColorFor("reference"), "design tab: reference");
        Check(DesignSystem.TabData != DesignSystem.TabSummary &&
              DesignSystem.TabSummary != DesignSystem.TabReference,
            "design tab: roles distinct");
    }

    private static CompiledStage Stage(CompiledDatabasePlan plan, string id)
    {
        return plan.Stages.FirstOrDefault(s => s.Id == id);
    }

    private static JObject DesignOf(CompiledStage createStage)
    {
        return createStage.Args["design"] as JObject;
    }

    private static void PersianPlanTests()
    {
        string json = @"{""title"":""دیتابیس مکتب نور"",""language"":""fa"",""entities"":[
          {""key"":""students"",""sheet"":""شاگردان"",""title"":""فهرست شاگردان"",""fields"":[
            {""key"":""name"",""label"":""نام"",""type"":""text"",""required"":true},
            {""key"":""phone"",""label"":""تلفن"",""type"":""phone""},
            {""key"":""fee"",""label"":""فیس (افغانی)"",""type"":""money"",""total"":true},
            {""key"":""paid"",""label"":""پرداخت‌شده (افغانی)"",""type"":""money"",""total"":true},
            {""key"":""balance"",""label"":""باقی‌مانده (افغانی)"",""type"":""formula"",""formula"":""{fee}-{paid}"",""total"":true},
            {""key"":""enrolled"",""label"":""تاریخ شمولیت"",""type"":""jalali-date""}],
           ""rows"":[{""name"":""احمد (نمونه)"",""phone"":""0700123456"",""fee"":12000,""paid"":8000,""enrolled"":""1403/07/15""},
                     {""name"":""مریم (نمونه)"",""phone"":""0799876543"",""fee"":12000,""paid"":12000,""enrolled"":""1403/07/16""}]}]}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, "design fa: spec parses", string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages, "design fa: within stage bound", plan.Stages.Count + " stages");
        Check(plan.Stages.Select(s => s.Id).Distinct().Count() == plan.Stages.Count,
            "design fa: stage ids unique");

        // columns: id A, name B, phone C, fee D, paid E, balance F, enrolled G; capacity 200 -> dataEnd 204
        var create = Stage(plan, "db-create-students");
        var design = DesignOf(create);
        Check(design != null, "design fa: design object embedded");
        Eq(true, (bool)design["rtl"], "design fa: RTL flag");
        Eq("Tahoma", (string)design["font"], "design fa: font");
        Eq(DesignSystem.TabData, (string)design["tabColor"], "design fa: data tab colour");
        Eq(DesignSystem.Accent, (string)design["header"]["fillColor"], "design fa: header fill");
        Eq(DesignSystem.AccentInk, (string)design["header"]["fontColor"], "design fa: header font colour");
        Eq("center", (string)design["header"]["alignment"], "design fa: header centred");
        Eq(DesignSystem.BandFill, (string)design["body"]["bandFill"], "design fa: band fill");
        Eq("landscape", (string)design["print"]["orientation"], "design fa: wide money table landscape");
        Eq(1, (int)design["print"]["fitToPagesWide"], "design fa: fit one page wide");
        Eq(0, (int)design["print"]["fitToPagesTall"], "design fa: fit tall auto");
        Eq("$4:$4", (string)design["print"]["repeatRows"], "design fa: repeat header row");
        Check(((string)design["print"]["footer"]).Contains("&P"), "design fa: footer page number");
        Eq(206, (int)design["totalsRow"]["row"], "design fa: totals row below capacity");
        var cols = (JArray)design["columns"];
        Eq(26.0, (double)cols[1]["width"], "design fa: name column width");
        Eq("right", (string)cols[1]["alignment"], "design fa: name alignment right");
        Eq("center", (string)cols[2]["alignment"], "design fa: phone alignment centre");
        Eq("right", (string)cols[3]["alignment"], "design fa: money alignment right");
        Eq(DesignSystem.MoneyFormatFa, (string)cols[3]["numberFormat"], "design fa: money format in design");
        Eq(true, (bool)cols[5]["derived"], "design fa: balance marked derived");
        var totals = (JArray)design["totalsRow"]["cells"];
        Check(totals.Any(t => (string)t["formula"] == "=SUM(F5:F204)"),
            "design fa: totals formula in design");
        var never = (JArray)design["actionMap"]["neverWrite"];
        Check(never.Any(n => ((string)n).StartsWith("A1:")), "design fa: action map protects title");
        Check(((JArray)design["actionMap"]["derivedDoNotType"])
                .Any(n => (string)n == "F5:F204"),
            "design fa: action map derived range");

        // Applied finishing stages.
        var header = plan.Stages.FirstOrDefault(s => s.Id.StartsWith("ds-hdr-"));
        Check(header != null, "design fa: header stage applied");
        if (header != null)
        {
            Eq("format_range", header.Tool, "design fa: header tool");
            var headerItem = DesignItem(plan, "شاگردان", "A4:G4");
            Check(headerItem != null, "design fa: header item merged");
            if (headerItem != null)
            {
                Eq(DesignSystem.Accent, (string)headerItem["fillColor"], "design fa: header stage fill");
                Eq(DesignSystem.AccentInk, (string)headerItem["fontColor"], "design fa: header stage font");
                Eq(true, (bool)headerItem["bold"], "design fa: header stage bold");
                Eq("center", (string)headerItem["horizontalAlignment"], "design fa: header stage centred");
                Eq(true, (bool)headerItem["wrapText"], "design fa: header stage wrap");
            }
        }
        // Cycle9: tab/print/band batch across sheets in
        // items; per-sheet coverage is exact via items.
        var tabItems = plan.Stages
            .Where(s => s.Id.StartsWith("ds-tab-"))
            .SelectMany(s => ((JArray)s.Args["args"]["items"])
                .OfType<JObject>()).ToList();
        var tab = tabItems.FirstOrDefault(item =>
            (string)item["sheet"] == "شاگردان");
        Check(tab != null &&
              (string)tab["color"] == DesignSystem.TabData &&
              plan.Stages.Where(s => s.Id.StartsWith("ds-tab-"))
                  .All(s => (string)s.Args["capability"] ==
                      "worksheet.tab_color"),
            "design fa: tab colour item applied");
        Check(tabItems.Any(item =>
                (string)item["color"] == DesignSystem.TabSummary),
            "design fa: summary tab colour distinct");
        // Batch lane: print setup once per sheet at the end
        // (batched ds-print page.setup items), deferred from
        // create — never both, never per-create PageSetup COM.
        Check(plan.Stages.Where(s => s.Id.StartsWith("ds-print-"))
                  .Sum(s => ((JArray)s.Args["args"]["items"]).Count) ==
                  plan.Sheets.Count,
            "design fa: end print-setup item per sheet");
        var createDesign = Stage(plan, "db-create-students")
            .Args["design"] as JObject;
        Check(createDesign != null &&
              (string)createDesign["print"]["orientation"] ==
                  DesignSystem.OrientationFor(
                      spec.Entities[0].Fields),
            "design fa: print orientation in create design");
        var band = plan.Stages
            .Where(s => s.Id.StartsWith("ds-band-"))
            .SelectMany(s => ((JArray)s.Args["args"]["items"])
                .OfType<JObject>())
            .FirstOrDefault(item =>
                (string)item["sheet"] == "شاگردان");
        Check(band != null &&
              (string)band["formula"] == "=ROW()/2=ROUND(ROW()/2,0)" &&
              (string)band["fillColor"] == DesignSystem.BandFill &&
              plan.Stages.Where(s => s.Id.StartsWith("ds-band-"))
                  .All(s => (string)s.Args["capability"] ==
                      "conditional.formula"),
            "design fa: banding item applied");
        var neg = plan.Stages.FirstOrDefault(s => s.Id.StartsWith("ds-neg-"));
        Check(neg != null && (string)neg.Args["capability"] == "conditional.cell_value" &&
              (string)neg.Args["args"]["fillColor"] == DesignSystem.DangerFill,
            "design fa: negative balance stage applied");
        var title = DesignItem(plan, "شاگردان", "A1:G1");
        Check(title != null && (string)title["fillColor"] == DesignSystem.AccentTint &&
              (int)title["fontSize"] == DesignSystem.TitleFontSize,
            "design fa: title banner item applied");

        // Totals row written with live SUMs and exact expected sample values.
        var totalsBalance = plan.Stages.FirstOrDefault(s =>
            s.Id.StartsWith("ds-totals-") && s.Args["cells"] is JArray &&
            ((JArray)s.Args["cells"]).OfType<JObject>()
                .Any(c => (string)c["address"] == "F206"));
        Check(totalsBalance != null &&
              StageLookup.CellFormula(plan, "balance") == "=SUM(F5:F204)",
            "design fa: totals SUM stage");
        if (totalsBalance != null)
            Eq(4000.0, Convert.ToDouble(totalsBalance.Checks
                .OfType<JObject>()
                .First(c => (string)c["address"] == "F206")["value"]),
                "design fa: totals expected balance 4000");
        var totalsLabel = plan.Stages
            .Where(s => s.Args["cells"] is JArray)
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>())
            .FirstOrDefault(c => (string)c["value"] == "مجموع");
        Check(totalsLabel != null, "design fa: totals label stage");
        var totalsStyle = plan.Stages
            .Where(s => s.Id.StartsWith("ds-hdr-"))
            .SelectMany(s => ((JArray)s.Args["ranges"])
                .OfType<JObject>())
            .FirstOrDefault(item =>
                ((string)item["address"] ?? "")
                    .StartsWith("A206", StringComparison.Ordinal));
        Check(totalsStyle != null && (bool)totalsStyle["bold"] &&
              (string)totalsStyle["fillColor"] == DesignSystem.AccentTint,
            "design fa: totals style bold tinted");

        // Per-column format stages carry design alignment + derived marking.
        var nameFormat = StageLookup.FormatItem(plan, spec, "students", "name");
        var bodyFormat = StageLookup.FormatBodyItem(plan, spec, "students");
        Check(nameFormat != null && (string)nameFormat["horizontalAlignment"] == "right" &&
              bodyFormat != null && (string)bodyFormat["border"] == "thin",
            "design fa: text column format stage, border batched on body");
        var balanceFormat = StageLookup.FormatItem(plan, spec, "students", "balance");
        Check(balanceFormat != null &&
              (string)balanceFormat["fillColor"] == DesignSystem.DerivedFill &&
              (bool)balanceFormat["italic"] &&
              (string)balanceFormat["horizontalAlignment"] == "right",
            "design fa: derived column marked");
        var feeFormat = StageLookup.FormatItem(plan, spec, "students", "fee");
        Check(feeFormat != null &&
              (string)feeFormat["numberFormat"] == DesignSystem.MoneyFormatFa,
            "design fa: money column format stage");

        // Summary design: value column highlighted, note
        // styled — merged into the summary sheet's ds-hdr
        // ranges stage (cycle8), items exact.
        var designItems = plan.Stages
            .Where(s => s.Id.StartsWith("ds-hdr-"))
            .SelectMany(s => ((JArray)s.Args["ranges"])
                .OfType<JObject>()).ToList();
        Check(designItems.Any(item =>
                  ((string)item["address"] ?? "")
                      .StartsWith("B5:B", StringComparison.Ordinal) &&
                  (bool)item["bold"]),
            "design fa: summary value item merged");
        Check(designItems.Any(item =>
                  item["autofitRows"] != null &&
                  (bool)item["autofitRows"] &&
                  (bool)item["wrapText"]),
            "design fa: summary note item merged");
        var summaryDesign = DesignOf(Stage(plan, "db-summary"));
        Eq("summary", (string)summaryDesign["role"], "design fa: summary role");
        Eq(DesignSystem.TabSummary, (string)summaryDesign["tabColor"], "design fa: summary tab in design");
    }

    private static void EnglishPlanTests()
    {
        string json = @"{""title"":""Library"",""language"":""en"",""capacity"":100,""entities"":[
          {""key"":""books"",""sheet"":""Books"",""title"":""Books"",""fields"":[
            {""key"":""title"",""label"":""Title"",""type"":""text""},
            {""key"":""price"",""label"":""Price (AFN)"",""type"":""money"",""total"":true},
            {""key"":""qty"",""label"":""Qty"",""type"":""number""},
            {""key"":""value"",""label"":""Value (AFN)"",""type"":""formula"",""formula"":""{price}*{qty}"",""total"":true}],
           ""rows"":[{""title"":""Sample book"",""price"":500,""qty"":3}]}]}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, "design en: spec parses", string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages, "design en: within stage bound", plan.Stages.Count + " stages");
        var design = DesignOf(Stage(plan, "db-create-books"));
        Eq(false, (bool)design["rtl"], "design en: no RTL");
        Eq("Calibri", (string)design["font"], "design en: font");
        var cols = (JArray)design["columns"];
        Eq("left", (string)cols[1]["alignment"], "design en: text alignment left");
        Eq("right", (string)cols[2]["alignment"], "design en: money alignment right");
        Eq(DesignSystem.MoneyFormatEn, (string)cols[2]["numberFormat"], "design en: money format");
        Check(((string)design["print"]["footer"]).Contains("Page &P of &N"),
            "design en: footer page numbers");
        var header = plan.Stages.FirstOrDefault(s => s.Id.StartsWith("ds-hdr-"));
        var headerItemEn = DesignItem(plan, "Books", "A4:E4");
        Check(header != null && headerItemEn != null &&
              (string)headerItemEn["fillColor"] == DesignSystem.Accent,
            "design en: header stage applied");
        var totals = plan.Stages.FirstOrDefault(s =>
            s.Id.StartsWith("ds-totals-") &&
            s.Args["cells"] is JArray &&
            ((JArray)s.Args["cells"]).OfType<JObject>().Any(c =>
                (string)c["formula"] == "=SUM(E5:E104)"));
        Check(totals != null, "design en: totals SUM stage");
        if (totals != null)
            Eq(1500.0, Convert.ToDouble(totals.Checks
                .OfType<JObject>()
                .First(c => (string)c["kind"] == "formula" &&
                    (string)c["address"] ==
                    (string)((JArray)totals.Args["cells"])
                        .OfType<JObject>()
                        .First(cell => (string)cell["formula"] ==
                            "=SUM(E5:E104)")["address"])
                ["value"]),
                "design en: totals expected value 1500");
        var label = plan.Stages
            .Where(s => s.Args["cells"] is JArray)
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>())
            .FirstOrDefault(c => (string)c["value"] == "Total");
        Check(label != null, "design en: totals label stage");
    }

    private static void ConsumptionTests()
    {
        // Subtitle + notes rows resolved from a compiled fa design.
        string json = @"{""title"":""مکتب"",""language"":""fa"",""entities"":[
          {""key"":""students"",""sheet"":""شاگردان"",""title"":""فهرست شاگردان"",""fields"":[
            {""key"":""name"",""label"":""نام"",""type"":""text""},
            {""key"":""fee"",""label"":""فیس (افغانی)"",""type"":""money"",""total"":true}],
           ""rows"":[{""name"":""احمد (نمونه)"",""fee"":100}]}]}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, "design consume fa: spec parses", string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var create = Stage(plan, "db-create-students");
        var design = DesignOf(create);
        var today = new DateTime(2026, 12, 19);
        var rows = DesignSystem.ResolveExcelRows(design, 4, 1, today);
        Check(rows.SplitHeading, "design consume fa: heading splits title/subtitle");
        Eq(2, rows.SubtitleRowNumber, "design consume fa: subtitle row 2");
        Check(rows.SubtitleText != null && rows.SubtitleText.Contains("ثبت و پیگیری") &&
              rows.SubtitleText.Contains(JalaliCalendar.Format(today)),
            "design consume fa: subtitle text + Jalali date", rows.SubtitleText);
        Eq("right", rows.SubtitleAlignment, "design consume fa: subtitle right");
        Eq(DesignSystem.Muted, rows.SubtitleFontColor, "design consume fa: subtitle muted");
        Check(rows.NotesText != null && rows.NotesText.Contains("یادداشت"),
            "design consume fa: notes text resolved");
        Eq((int)design["notes"]["row"], rows.NotesRowNumber,
            "design consume fa: notes row from design");
        Check(rows.NotesRowNumber > (int)design["totalsRow"]["row"],
            "design consume fa: notes below totals");
        // Heading check targets merged title row 1 only after the split.
        Check(create.Checks.Any(c => (string)c["kind"] == "heading" &&
              ((string)c["address"]).EndsWith("1")),
            "design consume fa: heading check is title row 1");
        var titleItem = DesignItem(plan, "شاگردان", "A1:C1");
        Check(titleItem != null &&
              !plan.Stages.Any(st => st.Id.StartsWith("ds-title-")),
            "design consume fa: title item merged, row 1 only");

        // English: Gregorian date, left alignment.
        var enDesign = DesignSystem.SheetDesign(
            new DatabaseSpec { Language = "en" }, "data", "Books",
            new List<DbField> { Field("name", "Name", "text") }, 104);
        var enRows = DesignSystem.ResolveExcelRows(enDesign, 4, 1, today);
        Check(enRows.SplitHeading && enRows.SubtitleText.Contains("2026-12-19"),
            "design consume en: subtitle + Gregorian date", enRows.SubtitleText);
        Eq("left", enRows.SubtitleAlignment, "design consume en: subtitle left");
        Check(enRows.NotesText != null && enRows.NotesText.StartsWith("Note:"),
            "design consume en: notes text");

        // Hostile/malformed design cannot write formulas or far rows.
        var hostile = new JObject
        {
            ["language"] = "en",
            ["subtitle"] = new JObject
            {
                ["row"] = 2, ["text"] = "=HYPERLINK(\"x\")",
                ["fontColor"] = "red;evil", ["alignment"] = "sideways",
                ["fontSize"] = 500
            },
            ["notes"] = new JObject { ["row"] = 1000000, ["text"] = "note" }
        };
        var hostileRows = DesignSystem.ResolveExcelRows(hostile, 4, 1, today);
        Check(!hostileRows.SplitHeading, "design consume: formula subtitle rejected");
        Check(hostileRows.NotesText == null, "design consume: far notes row rejected");
        var overData = new JObject
        {
            ["language"] = "en",
            ["notes"] = new JObject { ["row"] = 5, ["text"] = "over data" }
        };
        Check(DesignSystem.ResolveExcelRows(overData, 4, 10, today).NotesText == null,
            "design consume: notes over data rejected");
        Check(!DesignSystem.ResolveExcelRows(design, 3, 1, today).SplitHeading,
            "design consume: no split without spacer row");
        Check(DesignSystem.ResolveExcelRows(null, 4, 1, today).NotesText == null,
            "design consume: null design safe");

        // Word/PPT writer plans are the design constants, fa + en.
        var wordTitle = DesignSystem.Word.PlanFor("title", true);
        Eq(22, wordTitle.FontSize, "design word plan: title 22");
        Eq(DesignSystem.Accent, wordTitle.FontColor, "design word plan: title accent");
        Eq("center", wordTitle.Alignment, "design word plan: title centred");
        Eq("Tahoma", wordTitle.FontName, "design word plan: fa font");
        var wordBody = DesignSystem.Word.PlanFor("body", false);
        Eq(11, wordBody.FontSize, "design word plan: body 11");
        Eq("left", wordBody.Alignment, "design word plan: en body left");
        Eq("Calibri", wordBody.FontName, "design word plan: en font");
        Check(Math.Abs(wordBody.LineSpacing - 1.15) < 0.001,
            "design word plan: 1.15 spacing");
        Eq(16, DesignSystem.Word.PlanFor("heading", true).FontSize,
            "design word plan: heading 16");
        Eq("right", DesignSystem.Word.PlanFor("heading", true).Alignment,
            "design word plan: fa heading right");

        var pptFa = DesignSystem.Ppt.PlanFor(true);
        Eq(32, pptFa.TitleFontSizePt, "design ppt plan: title 32");
        Eq(20, pptFa.BodyFontSizePt, "design ppt plan: body 20");
        Eq("right", pptFa.Alignment, "design ppt plan: fa right");
        Eq(DesignSystem.Accent, pptFa.TitleColorHex, "design ppt plan: title accent");
        Eq("left", DesignSystem.Ppt.PlanFor(false).Alignment, "design ppt plan: en left");
        Eq(18.0, DesignSystem.Ppt.ClampFontSize(9), "design ppt plan: font floor 18");
        Eq(24.0, DesignSystem.Ppt.ClampFontSize(24), "design ppt plan: font kept above floor");
        Check(DesignSystem.IsPersianText("فهرست شاگردان"), "design script: Persian detected");
        Check(!DesignSystem.IsPersianText("Student list"), "design script: English detected");
        Check(!DesignSystem.IsPersianText(""), "design script: empty safe");
        // OLE colour is BGR: #0F4C5C -> 0x5C4C0F.
        Eq(0x5C4C0F, DesignSystem.OleColor(DesignSystem.Accent), "design ole: accent BGR");
        Eq(-1, DesignSystem.OleColor("teal"), "design ole: malformed rejected");
    }

    private static void WordPptTests()
    {
        Eq("right", DesignSystem.Word.Alignment(true), "design word: fa right");
        Eq("left", DesignSystem.Word.Alignment(false), "design word: en left");
        Eq(DesignSystem.Accent, DesignSystem.Word.TableHeaderFill, "design word: table header accent");
        Check(DesignSystem.Word.TableHeaderBold && DesignSystem.Word.TableHeaderRepeat,
            "design word: table header bold + repeat");
        Check(DesignSystem.Word.TitleFontSize > DesignSystem.Word.Heading1FontSize &&
              DesignSystem.Word.Heading1FontSize > DesignSystem.Word.BodyFontSize,
            "design word: type scale descending");
        Eq("PAGE", DesignSystem.Word.PageNumberField, "design word: page number field");

        Eq("right", DesignSystem.Ppt.Alignment(true), "design ppt: fa right");
        Check(DesignSystem.Ppt.TitleFits("Quarterly report"), "design ppt: short title fits");
        Check(!DesignSystem.Ppt.TitleFits(new string('x', DesignSystem.Ppt.MaxTitleChars + 1)),
            "design ppt: long title rejected");
        Check(DesignSystem.Ppt.BulletsFit(new[] { "One", "Two" }), "design ppt: few bullets fit");
        Check(!DesignSystem.Ppt.BulletsFit(Enumerable.Range(0, DesignSystem.Ppt.MaxBulletsPerSlide + 1)
                .Select(i => "b" + i)),
            "design ppt: too many bullets rejected");
        Check(!DesignSystem.Ppt.BulletsFit(new[] { new string('x', DesignSystem.Ppt.MaxBulletChars + 1) }),
            "design ppt: long bullet rejected");
        Check(DesignSystem.Ppt.BodyFontSize >= DesignSystem.Ppt.MinimumFontSize,
            "design ppt: body at or above minimum size");
    }
}
