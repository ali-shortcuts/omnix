using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db1837d26: SheetDesign backlog + capacity/hint/choice-width.
// SheetDesign died on null spec/fields/null field entries and
// emitted negative/over-Excel rows for dataEnd at int extremes
// (capacity overflow parity); title/role were emitted verbatim
// (formula/bidi title, unknown role); split-total choices were
// walked unbounded with null/blank/duplicate rows. Substring
// hints misread program/banknote/stockholm/descending and
// تلگرام/مسیر/نامه as gram/note/stock/desc/سیر/نام. Choice
// columns were a fixed 16 wide whatever the longest choice.
internal static class BughuntDb1837d26Tests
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
        SheetNulls(); SheetBounds(); Hints(); ChoiceWidth(); Capacity();
    }

    private static DbField F(string key, string label, string type)
    { return new DbField { Key = key, Label = label, Type = type }; }

    private static JObject TrySheet(DatabaseSpec spec, string role,
        string title, List<DbField> fields, int dataEnd, string name)
    {
        try { return DesignSystem.SheetDesign(spec, role, title, fields, dataEnd); }
        catch (Exception ex)
        {
            Check(false, name, ex.GetType().Name + ": " + ex.Message);
            return new JObject();
        }
    }

    private static void SheetNulls()
    {
        var empty = TrySheet(null, null, null, null, 204,
            "db1837 sheet: null spec/fields does not throw");
        Eq("en", (string)empty["language"],
            "db1837 sheet: null spec defaults en like NumberFormatFor");
        Eq("data", (string)empty["role"], "db1837 sheet: null role is data");
        Eq("", (string)empty["title"]?["text"],
            "db1837 sheet: null title is empty text");
        Eq(0, ((JArray)empty["columns"])?.Count ?? -1,
            "db1837 sheet: null fields is zero columns");

        var fa = new DatabaseSpec { Language = "fa" };
        var withNull = TrySheet(fa, "data", "فهرست",
            new List<DbField> { F("name", "نام", "text"), null,
                F("fee", "فیس", "money") }, 204,
            "db1837 sheet: null field entry does not throw");
        Eq(3, ((JArray)withNull["columns"])?.Count ?? -1,
            "db1837 sheet: null entry keeps its column position");
        Eq("C", (string)withNull["columns"]?[2]?["column"],
            "db1837 sheet: column after null entry stays C");

        // Split-total choices: null/blank/duplicate/unsafe entries
        // must not become totals rows; the walk is capped.
        var currency = F("currency", "واحد پول", "choice");
        currency.Choices = new List<string>
            { "افغانی", null, "  ", "افغانی", "دالر", "=SUM(A1)" };
        var amount = F("amount", "مبلغ", "money"); amount.Total = true;
        var split = TrySheet(fa, "data", "فروش",
            new List<DbField> { currency, amount }, 204,
            "db1837 sheet: null/blank split choices do not throw");
        var labels = ((JArray)split["totalsRow"]?["cells"])?
            .Select(c => (string)c["label"]).Distinct().ToList()
            ?? new List<string>();
        Check(labels.Count(l => l == "مجموع افغانی") == 1 &&
              labels.Contains("مجموع دالر") &&
              !labels.Any(l => l.Contains("SUM")),
            "db1837 sheet: split rows deduped, formula choice dropped",
            string.Join("|", labels));

        Eq(DesignSystem.TabSummary,
            DesignSystem.TabColorFor("ｓｕｍｍａｒｙ"),
            "db1837 tab: fullwidth summary role folds");
        Eq(DesignSystem.TabReference,
            DesignSystem.TabColorFor(" reference "),
            "db1837 tab: padded reference role kept");

        string subtitle = null, notes = null;
        try
        {
            subtitle = DesignSystem.SubtitleText(null, null);
            notes = DesignSystem.NotesText(new DatabaseSpec
            {
                Language = "en",
                Entities = new List<DbEntity> { null,
                    new DbEntity { Fields = null } }
            });
        }
        catch (Exception ex)
        { Check(false, "db1837 sheet: null spec/entity text", ex.Message); }
        Check(subtitle != null && subtitle.Contains("Daily register"),
            "db1837 sheet: null spec subtitle is English", subtitle);
        Check(notes != null && notes.StartsWith("Note:"),
            "db1837 sheet: null entity notes survive", notes);

        JObject map = null;
        try
        {
            map = DesignSystem.ActionMap(null,
                new List<DbField> { null, F("fee", "Fee", "money") },
                int.MaxValue, null, int.MaxValue, int.MinValue);
        }
        catch (Exception ex)
        { Check(false, "db1837 actionmap: null/extreme inputs", ex.Message); }
        Check(map != null &&
              ((string)map["selectForFormat"] ?? "").EndsWith("1048576") == false &&
              !((string)map["selectForFormat"] ?? "").Contains("-"),
            "db1837 actionmap: extreme rows clamped, no negative range",
            map == null ? null : (string)map["selectForFormat"]);
    }

    private static void SheetBounds()
    {
        var en = new DatabaseSpec { Language = "en" };
        var fields = new List<DbField> { F("name", "Name", "text") };
        var huge = TrySheet(en, "data", "List", fields, int.MaxValue,
            "db1837 sheet: dataEnd int.MaxValue does not throw");
        int notesRow = (int?)huge["notes"]?["row"] ?? -1;
        int totalsRow = (int?)huge["totalsRow"]?["row"] ?? -1;
        Check(totalsRow > 5 && notesRow > totalsRow && notesRow <= 1048576 &&
              !((string)huge["body"]?["range"] ?? "").Contains("2147483647"),
            "db1837 sheet: huge dataEnd notes row inside Excel",
            "totals=" + totalsRow + " notes=" + notesRow);
        Check(!((string)huge["body"]?["range"] ?? "").Contains("-"),
            "db1837 sheet: huge dataEnd body range not negative",
            (string)huge["body"]?["range"]);

        var tiny = TrySheet(en, "data", "List", fields, -5,
            "db1837 sheet: negative dataEnd does not throw");
        Eq("A5:A5", (string)tiny["body"]?["range"],
            "db1837 sheet: negative dataEnd clamps to first data row");

        foreach (string bad in new[]
            { "=SUM(A1)", "Title\u202Eevil", "Line1\nLine2",
              new string('x', 500) })
        {
            var d = TrySheet(en, "evil\u202E", bad, fields, 204,
                "db1837 sheet: unsafe title does not throw");
            Eq("", (string)d["title"]?["text"],
                "db1837 sheet: formula/bidi/newline/overlong title dropped");
            Eq("data", (string)d["role"],
                "db1837 sheet: unknown role normalises to data");
        }
        var summary = TrySheet(en, " SUMMARY ", "Report", fields, 204,
            "db1837 sheet: padded summary role");
        Eq("summary", (string)summary["role"],
            "db1837 sheet: summary role normalised");
        Eq(DesignSystem.TabSummary, (string)summary["tabColor"],
            "db1837 sheet: summary tab colour");
    }

    private static void Hints()
    {
        var en = new DatabaseSpec { Language = "en" };
        var fa = new DatabaseSpec { Language = "fa" };
        // False positives: hint buried inside another word.
        Eq(DesignSystem.IntegerFormat, DesignSystem.NumberFormatFor(en,
            F("program_count", "Program count", "number")),
            "db1837 hint: program is not gram");
        Eq(20.0, DesignSystem.WidthFor(
            F("banknote", "Banknote", "text")),
            "db1837 hint: banknote is not a note");
        Check(!DesignSystem.WrapFor(F("banknote", "Banknote", "text")),
            "db1837 hint: banknote does not wrap");
        Eq(DesignSystem.IntegerFormat, DesignSystem.NumberFormatFor(en,
            F("stockholm", "Stockholm", "number")),
            "db1837 hint: stockholm is not stock");
        Eq(20.0, DesignSystem.WidthFor(
            F("descending", "Descending", "text")),
            "db1837 hint: descending is not desc");
        Eq(20.0, DesignSystem.WidthFor(F("letter", "نامه", "text")),
            "db1837 hint: نامه is not نام");
        Eq(DesignSystem.IntegerFormat, DesignSystem.NumberFormatFor(fa,
            F("route", "مسیر", "number")),
            "db1837 hint: مسیر is not سیر");
        Eq(DesignSystem.IntegerFormat, DesignSystem.NumberFormatFor(fa,
            F("telegram", "تلگرام", "number")),
            "db1837 hint: تلگرام is not گرام");
        // True positives kept.
        Eq(36.0, DesignSystem.WidthFor(
            F("description", "Description", "text")),
            "db1837 hint: description still long text");
        Eq(36.0, DesignSystem.WidthFor(F("notes", "Notes", "text")),
            "db1837 hint: notes still long text");
        Eq(26.0, DesignSystem.WidthFor(F("surname", "Surname", "text")),
            "db1837 hint: surname still name-like");
        Eq(26.0, DesignSystem.WidthFor(
            F("full_name", "Full name", "text")),
            "db1837 hint: full_name still name-like");
        Eq(DesignSystem.DecimalFormat, DesignSystem.NumberFormatFor(en,
            F("weight_grams", "Weight (grams)", "number")),
            "db1837 hint: grams still decimal");
        Eq(DesignSystem.DecimalFormat, DesignSystem.NumberFormatFor(en,
            F("quantity", "Quantity", "number")),
            "db1837 hint: quantity still decimal");
        Eq(36.0, DesignSystem.WidthFor(F("memo", "توضیحات", "text")),
            "db1837 hint: توضیحات still long text");
        Eq(36.0, DesignSystem.WidthFor(F("memo", "یادداشت‌ها", "text")),
            "db1837 hint: یادداشت‌ها still long text");
        Eq(26.0, DesignSystem.WidthFor(
            F("family", "نام‌خانوادگی", "text")),
            "db1837 hint: نام‌خانوادگی still name-like");
        Eq(DesignSystem.PercentFormat, DesignSystem.NumberFormatFor(fa,
            F("discount", "فیصدی تخفیف", "number")),
            "db1837 hint: فیصدی still percent");
        Eq(DesignSystem.DecimalFormat, DesignSystem.NumberFormatFor(fa,
            F("distance", "کیلومتر", "number")),
            "db1837 hint: کیلومتر still decimal");
        Eq(DesignSystem.DecimalFormat, DesignSystem.NumberFormatFor(fa,
            F("total_weight", "وزن‌کل", "number")),
            "db1837 hint: وزن‌کل still decimal");
    }

    private static void ChoiceWidth()
    {
        var status = F("status", "Status", "choice");
        Eq(16.0, DesignSystem.WidthFor(status),
            "db1837 choice: no choices keeps 16");
        status.Choices = new List<string> { "بلی", "نخیر" };
        status.Label = "حالت";
        Eq(12.0, DesignSystem.WidthFor(status),
            "db1837 choice: short choices narrow to 12");
        status.Label = "واحد پول انتخابی مشتری";
        Check(DesignSystem.WidthFor(status) >= 22,
            "db1837 choice: long heading widens column",
            DesignSystem.WidthFor(status).ToString());
        var kind = F("kind", "Kind", "choice");
        kind.Choices = new List<string>
            { "Short", new string('x', 28), null };
        Eq(30.0, DesignSystem.WidthFor(kind),
            "db1837 choice: longest choice + padding");
        kind.Choices = new List<string> { new string('x', 80) };
        Eq(36.0, DesignSystem.WidthFor(kind),
            "db1837 choice: huge choice capped at 36");
    }

    private static void Capacity()
    {
        // Display consumers of a direct spec (parser/compiler cap
        // capacity at 20..500): int.MaxValue overflowed dataEnd
        // negative in explainer/preview ranges.
        var spec = new DatabaseSpec
        {
            Language = "en", Capacity = int.MaxValue
        };
        var items = new DbEntity
        {
            Key = "items", Sheet = "Items",
            Fields = new List<DbField>
                { F("name", "Name", "text"), F("price", "Price", "money") }
        };
        var pull = F("price", "Price", "money");
        pull.AutoFromEntity = "items";
        pull.AutoFromValueField = "price";
        var sales = new DbEntity
        {
            Key = "sales", Sheet = "Sales",
            Fields = new List<DbField> { F("item", "Item", "text"), pull }
        };
        spec.Entities = new List<DbEntity> { items, sales };
        string explained = null;
        try { explained = FormulaExplainer.ForField(spec, sales, pull); }
        catch (Exception ex)
        { Check(false, "db1837 capacity: explainer overflow", ex.Message); }
        Check(explained != null && explained.Contains("B504") &&
              !explained.Contains("-"),
            "db1837 capacity: explainer range clamps to capacity cap",
            explained);

        var plan = new CompiledDatabasePlan();
        plan.Sheets.Add("Sales");
        BuildPreviewDiff diff = null;
        try { diff = BuildPreviewDiff.Build(spec, plan); }
        catch (Exception ex)
        { Check(false, "db1837 capacity: preview overflow", ex.Message); }
        Check(diff != null && diff.Entries.All(e =>
                !(e.TextEn ?? "").Contains("row -") &&
                !(e.Address ?? "").Contains("-")),
            "db1837 capacity: preview ranges never negative",
            diff == null ? null : string.Join("|",
                diff.Entries.Select(e => e.Address + " " + e.TextEn)));
    }
}
