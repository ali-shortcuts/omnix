using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db1807d26: CellCitation / FormulaExplainer / DesignSystem slice.
// Citation display text quoted sheet/label/criteria verbatim, so a
// quote, newline or bidi override forged extra citation lines;
// ReportText died on a null citation; DatabaseCitations.Build died
// on null stages/entities/fields/metrics, a dependency cycle and a
// zero-field entity (ColumnLetter(0) throws), and a pending grouped
// fill whose address overflowed ColumnNumber (or whose Args shape
// was malformed) stopped blocking the formula-column citation.
// FormulaExplainer threw for a missing autoFrom value field,
// explained a placeholder-free formula as "from ;", missed the
// {a}-{a} balance shape, and printed "in ." for a missing range.
// DesignSystem BoundedText refused only a leading '=' (the sibling
// formula-injection guard also refuses + - @) and let bidi/BOM/lone
// surrogates reach the sheet; OleColor/ContrastRatio accepted
// whitespace/sign "hex"; MoneyFormatForCurrency labelled qualified
// dollars the currency vocabulary knows (باهاما/فیجی) and mixed
// افغانی+دالر as USD while missing Arabic-keyboard/fullwidth
// spellings; hint matching missed فيصد/يادداشت/％ folds;
// IsPersianText counted digits/punctuation as Persian and missed
// presentation forms and fullwidth Latin; Ppt fit checks accepted
// blank/bidi/newline titles and bullets.
internal static class BughuntDb1807d26Tests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }
    private static void Eq(object expected, object actual, string name)
    { _eq(expected, actual, name); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check; _eq = eq;
        CitationDisplay(); CitationBuild(); Explainer();
        DesignText(); Colors(); Money(); Hints(); Script(); PptFit();
    }

    private static int Count(string text, char c)
    { return (text ?? "").Count(ch => ch == c); }

    private static void CitationDisplay()
    {
        string forged = CellCitation.FormatSheetRange(
            "Evil\" A1\n• \"Fake\" Z9", "B7", false);
        Check(Count(forged, '"') == 2 && !forged.Contains("\n"),
            "db1807 citation: sheet quote/newline cannot forge a citation",
            forged);
        string bidi = CellCitation.FormatSheetRange(
            "شاگردان\u202E", "B7", true);
        Check(!bidi.Contains("\u202E"),
            "db1807 citation: bidi override stripped from sheet", bidi);
        Eq("\"Students\"", CellCitation.FormatSheetRange(
            "Students", "B7\n• \"Fake\" Z9", false),
            "db1807 citation: malformed address dropped, not echoed");
        Eq("\"Students\" $B$7:$B$9", CellCitation.FormatSheetRange(
            "Students", "$B$7:$B$9", false),
            "db1807 citation: absolute A1 range kept");

        string report = null;
        try
        {
            report = DatabaseCitations.ReportText(new List<CellCitation>
            {
                null,
                new CellCitation
                {
                    Sheet = "Students", Address = "B7",
                    Label = "Fees\n• \"Fake\" Z9 — forged",
                    Explanation = "note\u202E\nforged line"
                }
            }, false);
        }
        catch (Exception ex) { report = "THREW " + ex.GetType().Name; }
        Check(report != null && report.Split('\n').Length == 2 &&
              !report.Contains("\u202E"),
            "db1807 citation: report one line per citation, null skipped",
            report);
    }

    private static DatabaseSpec SpecWith(DbEntity entity)
    {
        var spec = new DatabaseSpec { Language = "en" };
        if (entity != null) spec.Entities.Add(entity);
        return spec;
    }

    private static CompiledStage Stage(string id, JObject args = null)
    { return new CompiledStage { Id = id, Args = args }; }

    private static void CitationBuild()
    {
        var nullPlan = new CompiledDatabasePlan { Stages = null };
        var nullSpec = new DatabaseSpec { Language = "en", Entities = null };
        int count = -1;
        try { count = DatabaseCitations.Build(nullSpec, nullPlan).Count; }
        catch { count = -2; }
        Eq(0, count, "db1807 build: null entities/stages safe");

        // Dependency cycle: DependencyOrder returns null.
        var a = new DbEntity { Key = "a", Sheet = "A", Title = "A" };
        a.Fields.Add(new DbField
        { Key = "x", Label = "X", Type = "text", AutoFromEntity = "b" });
        var b = new DbEntity { Key = "b", Sheet = "B", Title = "B" };
        b.Fields.Add(new DbField
        { Key = "y", Label = "Y", Type = "text", AutoFromEntity = "a" });
        var cycleSpec = SpecWith(a); cycleSpec.Entities.Add(b);
        var cyclePlan = new CompiledDatabasePlan();
        cyclePlan.Stages.Add(Stage("db-create-a"));
        count = -1;
        try { count = DatabaseCitations.Build(cycleSpec, cyclePlan).Count; }
        catch { count = -2; }
        Check(count >= 0, "db1807 build: dependency cycle safe",
            "count=" + count);

        var empty = new DbEntity { Key = "e", Sheet = "E", Title = "E" };
        var emptyPlan = new CompiledDatabasePlan();
        emptyPlan.Stages.Add(Stage("db-create-e"));
        count = -1;
        try
        { count = DatabaseCitations.Build(SpecWith(empty), emptyPlan).Count; }
        catch { count = -2; }
        Eq(0, count, "db1807 build: zero-field entity skipped");

        var summarySpec = SpecWith(null);
        summarySpec.Summary = new DbSummary
        { Sheet = "S", Title = "S", Metrics = null };
        var summaryPlan = new CompiledDatabasePlan();
        summaryPlan.Stages.Add(Stage("db-summary"));
        count = -1;
        try
        { count = DatabaseCitations.Build(summarySpec, summaryPlan).Count; }
        catch { count = -2; }
        Eq(0, count, "db1807 build: null summary metrics safe");

        // Pending grouped fill with an overflowing/malformed address
        // or Args shape must still block the formula citation: the
        // column is not proven filled.
        foreach (var fillArgs in new[]
        {
            new JObject { ["args"] = new JObject
            {
                ["sheet"] = "E",
                ["address"] = "AAAAAAAAAAAA1:ZZZZZZZZZZZZ9"
            } },
            new JObject { ["args"] = "nope" },
            new JObject { ["args"] = new JObject
            { ["sheet"] = 123, ["address"] = 456 } }
        })
        {
            var entity = new DbEntity { Key = "e", Sheet = "E", Title = "E" };
            entity.Fields.Add(new DbField
            { Key = "id", Label = "ID", Type = "id" });
            entity.Fields.Add(new DbField
            { Key = "f", Label = "F", Type = "formula", Formula = "{id}+1" });
            var plan = new CompiledDatabasePlan();
            plan.Stages.Add(Stage("db-create-e"));
            plan.Stages.Add(Stage("db-fill-e-other", fillArgs));
            bool cited = true;
            try
            {
                cited = DatabaseCitations.Build(SpecWith(entity), plan, 1)
                    .Any(c => c.Kind == CitationKind.FormulaColumn);
            }
            catch { cited = true; }
            Check(!cited,
                "db1807 build: pending malformed grouped fill blocks citation",
                fillArgs.ToString());
        }
    }

    private static void Explainer()
    {
        var spec = new DatabaseSpec { Language = "en" };
        var target = new DbEntity { Key = "t", Sheet = "T", Title = "T" };
        target.Fields.Add(new DbField
        { Key = "name", Label = "Name", Type = "text" });
        var entity = new DbEntity { Key = "e", Sheet = "E", Title = "E" };
        var pulled = new DbField
        {
            Key = "p", Label = "P", Type = "text",
            AutoFromEntity = "t", AutoFromValueField = "missing"
        };
        entity.Fields.Add(pulled);
        spec.Entities.Add(target); spec.Entities.Add(entity);
        string text = "THREW";
        try { text = FormulaExplainer.ForField(spec, entity, pulled); }
        catch { }
        Eq(null, text,
            "db1807 explain: missing autoFrom value field is null, not throw");

        var constant = new DbField
        { Key = "c", Label = "C", Type = "formula", Formula = "5" };
        text = FormulaExplainer.ForField(spec, entity, constant);
        Check(text != null && !text.Contains("from ;") &&
              !text.Contains("from  "),
            "db1807 explain: placeholder-free formula has no empty inputs",
            text);

        entity.Fields.Add(new DbField
        { Key = "a", Label = "A", Type = "number" });
        var selfBalance = new DbField
        { Key = "s", Label = "S", Type = "formula", Formula = "{a}-{a}" };
        text = FormulaExplainer.ForField(spec, entity, selfBalance);
        Check(text != null && text.Contains("minus"),
            "db1807 explain: {a}-{a} is a balance", text);

        text = FormulaExplainer.Explain(FormulaKind.CountIf, false,
            "Status", "\"E\" B5:B204", "x\" (\"Fake\" Z9)\n• forged");
        Check(Count(text, '"') == 6 && !text.Contains("\n"),
            "db1807 explain: criteria quote/newline cannot forge a range",
            text);

        text = FormulaExplainer.Explain(FormulaKind.Sum, false,
            "Fee\u202E", null);
        Eq("Adds up \"Fee\".", text,
            "db1807 explain: missing range omitted, bidi stripped");
        Eq("Counts the rows.", FormulaExplainer.Explain(
            FormulaKind.Count, false, null, null),
            "db1807 explain: count without range");

        text = FormulaExplainer.Explain(FormulaKind.Sum, true,
            "«Fee» forged «x»", "«S» B2:B9");
        Check(Count(text, '«') == 2,
            "db1807 explain: pre-quoted label cannot nest quotes", text);
    }

    private static DesignSystem.ExcelRowPlan Rows(string subtitle,
        string notes)
    {
        var design = new JObject { ["language"] = "en" };
        if (subtitle != null)
            design["subtitle"] = new JObject
            { ["row"] = 2, ["text"] = subtitle };
        if (notes != null)
            design["notes"] = new JObject
            { ["row"] = 20, ["text"] = notes };
        return DesignSystem.ResolveExcelRows(
            design, 4, 1, new DateTime(2026, 12, 26));
    }

    private static void DesignText()
    {
        Check(!Rows("+cmd|'/C calc'!A0", null).SplitHeading,
            "db1807 design: leading + subtitle refused");
        Check(!Rows("@SUM(A1)", null).SplitHeading,
            "db1807 design: leading @ subtitle refused");
        Check(!Rows("＠SUM(A1)", null).SplitHeading,
            "db1807 design: fullwidth ＠ subtitle refused");
        Check(Rows(null, "-SUM(A1)").NotesText == null,
            "db1807 design: leading - notes refused");
        Check(Rows(null, "note\u202Eevil").NotesText == null,
            "db1807 design: bidi notes refused");
        Check(Rows(null, "note\uD800").NotesText == null,
            "db1807 design: lone-surrogate notes refused");
        Check(!Rows("\uFEFFDaily register", null).SplitHeading,
            "db1807 design: BOM subtitle refused");
        Check(Rows("Daily register", "Plain note").NotesText == "Plain note",
            "db1807 design: plain text still accepted");
    }

    private static void Colors()
    {
        Eq(-1, DesignSystem.OleColor("# 12345"),
            "db1807 color: whitespace hex rejected");
        Eq(-1, DesignSystem.OleColor("#12345 "),
            "db1807 color: trailing-space hex rejected");
        bool argument = false;
        try { DesignSystem.ContrastRatio("#-10000", "#FFFFFF"); }
        catch (ArgumentException) { argument = true; }
        catch { }
        Check(argument, "db1807 color: signed hex is ArgumentException");
        argument = false;
        try { DesignSystem.ContrastRatio("#GGGGGG", "#FFFFFF"); }
        catch (ArgumentException) { argument = true; }
        catch { }
        Check(argument, "db1807 color: non-hex is ArgumentException");

        var design = new JObject
        {
            ["language"] = "en",
            ["subtitle"] = new JObject
            {
                ["row"] = 2, ["text"] = "Daily",
                ["fontColor"] = "# 12345"
            }
        };
        Eq(DesignSystem.Muted, DesignSystem.ResolveExcelRows(
            design, 4, 1, new DateTime(2026, 12, 26)).SubtitleFontColor,
            "db1807 color: malformed design colour falls back");
    }

    private static void Money()
    {
        var fa = new DatabaseSpec { Language = "fa" };
        var en = new DatabaseSpec { Language = "en" };
        Eq(null, DesignSystem.MoneyFormatForCurrency(fa, "دالر باهاما"),
            "db1807 money: Bahamian dollar is not USD format");
        Eq(null, DesignSystem.MoneyFormatForCurrency(fa, "دالر فیجی"),
            "db1807 money: Fiji dollar is not USD format");
        Eq(null, DesignSystem.MoneyFormatForCurrency(fa, "افغانی و دالر"),
            "db1807 money: mixed currency has no single format");
        Eq(DesignSystem.MoneyFormatFa,
            DesignSystem.MoneyFormatForCurrency(fa, "افغاني"),
            "db1807 money: Arabic-keyboard افغاني folds");
        Eq(DesignSystem.MoneyFormatPkrFa,
            DesignSystem.MoneyFormatForCurrency(fa, "كلدار"),
            "db1807 money: Arabic-keyboard كلدار folds");
        Eq(DesignSystem.MoneyFormatUsdEn,
            DesignSystem.MoneyFormatForCurrency(en, "ＵＳＤ"),
            "db1807 money: fullwidth USD folds");
        Eq(DesignSystem.MoneyFormatUsdFa,
            DesignSystem.MoneyFormatForCurrency(fa, "دالر امریکایی"),
            "db1807 money: qualified US dollar kept");
    }

    private static DbField Field(string key, string label, string type)
    { return new DbField { Key = key, Label = label, Type = type }; }

    private static void Hints()
    {
        var fa = new DatabaseSpec { Language = "fa" };
        var en = new DatabaseSpec { Language = "en" };
        Eq(DesignSystem.PercentFormat, DesignSystem.NumberFormatFor(
            en, Field("discount", "Discount ％", "number")),
            "db1807 hint: fullwidth percent folds");
        Eq(DesignSystem.PercentFormat, DesignSystem.NumberFormatFor(
            fa, Field("discount", "فيصد تخفيف", "number")),
            "db1807 hint: Arabic-keyboard فيصد folds");
        Eq(36.0, DesignSystem.WidthFor(
            Field("memo", "يادداشت", "text")),
            "db1807 hint: Arabic-keyboard يادداشت is long text");
        Check(DesignSystem.WrapFor(Field("memo", "يادداشت", "text")),
            "db1807 hint: Arabic-keyboard يادداشت wraps");
        Eq(DesignSystem.DecimalFormat, DesignSystem.NumberFormatFor(
            en, Field("qty", "Qty", "number")),
            "db1807 hint: qty measured quantity keeps decimals");
        Eq(DesignSystem.MoneyFormatUsdFa, DesignSystem.NumberFormatFor(
            fa, Field("fee", "Fee (ＵＳＤ)", "money")),
            "db1807 hint: fullwidth USD heading folds");
    }

    private static void Script()
    {
        Check(!DesignSystem.IsPersianText("۱۲۳۴۵"),
            "db1807 script: Persian digits alone are not Persian text");
        Check(!DesignSystem.IsPersianText("؟؟؟"),
            "db1807 script: Arabic punctuation alone is not Persian text");
        Check(!DesignSystem.IsPersianText("ＡＢＣＤＥ سلام"),
            "db1807 script: fullwidth Latin counts as Latin");
        Check(DesignSystem.IsPersianText("ﻡﺮﺣﺒﺎ"),
            "db1807 script: presentation forms count as Arabic");
        Check(DesignSystem.IsPersianText("فهرست شاگردان"),
            "db1807 script: Persian kept");
        Check(!DesignSystem.IsPersianText("Student list"),
            "db1807 script: English kept");
    }

    private static void PptFit()
    {
        Check(!DesignSystem.Ppt.TitleFits("Title\u202Eevil"),
            "db1807 ppt: bidi title does not fit");
        Check(!DesignSystem.Ppt.TitleFits("Line1\nLine2"),
            "db1807 ppt: newline title does not fit");
        Check(!DesignSystem.Ppt.TitleFits("   "),
            "db1807 ppt: blank title does not fit");
        Check(!DesignSystem.Ppt.BulletsFit(new[] { "ok", "" }),
            "db1807 ppt: blank bullet does not fit");
        Check(!DesignSystem.Ppt.BulletsFit(new[] { "ok\uD800" }),
            "db1807 ppt: lone-surrogate bullet does not fit");
        Check(DesignSystem.Ppt.BulletsFit(new[] { "One", "Two" }),
            "db1807 ppt: plain bullets kept");

        Eq("right", DesignSystem.AlignmentFor(null, true),
            "db1807 design: null field alignment defaults");
        Eq(20.0, DesignSystem.WidthFor(null),
            "db1807 design: null field width defaults");
        Check(!DesignSystem.WrapFor(null),
            "db1807 design: null field does not wrap");
        Eq("portrait", DesignSystem.OrientationFor(null),
            "db1807 design: null fields portrait");
        Eq(null, DesignSystem.NumberFormatFor(null, null),
            "db1807 design: null spec/field format safe");
    }
}
