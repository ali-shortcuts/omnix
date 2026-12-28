using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 25a0c8a, cycle
// 2026-12-24 17:07 Kabul). COM-bound fixes are source contracts,
// as in previous shards.
internal static class BughuntDb1707Tests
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
        SynonymDimensions();
        DerivedUsdAndPercentFormat();
        AggregateMoneySemantics();
        WordBiJournalSnapshot();
        WordNullText();
        WordJournalIndexParse();
        DimensionChoicesOnly();
        PercentTotalGuard();
        PptJournalGuards();
    }

    private static void SynonymDimensions()
    {
        // Weak models write synonym choices for ONE currency/unit
        // (افغانی/AFN, کیلو/kg). Dimension detection counted distinct
        // strings, so totals split into two rows for the same
        // currency/unit and each row showed only part of the money.
        var spec = Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""currency"",""label"":""واحد پول"",""type"":""choice""," +
            @"""choices"":[""افغانی"",""AFN""]}," +
            @"{""key"":""unit"",""label"":""واحد"",""type"":""choice""," +
            @"""choices"":[""کیلو"",""kg""]}," +
            @"{""key"":""qty"",""label"":""مقدار"",""type"":""number"",""total"":true}," +
            @"{""key"":""amount"",""label"":""مبلغ"",""type"":""money"",""total"":true}]," +
            @"""rows"":[{""currency"":""افغانی"",""unit"":""کیلو"",""qty"":2,""amount"":100}," +
            @"{""currency"":""AFN"",""unit"":""kg"",""qty"":3,""amount"":50}]}]}",
            "bughunt-db1707: synonym spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        Check(AccountingSemantics.CurrencyField(sales) == null,
            "bughunt-db1707: افغانی/AFN is one currency, no split");
        Check(AccountingSemantics.UnitField(sales) == null,
            "bughunt-db1707: کیلو/kg is one unit, no split");
        // DB4: collapse left one choice per field; the compiler's
        // 2-choice minimum must exempt exactly that kept spelling
        // (a spec listing one choice outright stays refused), and
        // the amount total is one unsplit sum over both rows.
        Check(!Throws(() => DatabaseCompiler.Compile(spec)),
            "bughunt-db1707: collapsed synonym spec compiles");
        Check(spec.Summary.Metrics.Count(m =>
                  m.Entity == "sales" &&
                  (m.Field == "amount" || m.SumField == "amount")) == 1,
            "bughunt-db1707: one unsplit amount total",
            string.Join(",", spec.Summary.Metrics.Select(m =>
                m.Aggregate + ":" + m.Field + ":" + m.Criteria)));

        var mixed = Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""currency"",""label"":""واحد پول"",""type"":""choice""," +
            @"""choices"":[""افغانی"",""دالر""]}," +
            @"{""key"":""unit"",""label"":""واحد"",""type"":""choice""," +
            @"""choices"":[""کیلو"",""کارتن""]}," +
            @"{""key"":""amount"",""label"":""مبلغ"",""type"":""money"",""total"":true}]," +
            @"""rows"":[{""currency"":""افغانی"",""unit"":""کیلو"",""amount"":100}]}]}",
            "bughunt-db1707: mixed spec parses");
        if (mixed == null) return;
        var msales = mixed.Entity("sales");
        Check(AccountingSemantics.CurrencyField(msales) != null,
            "bughunt-db1707: افغانی/دالر still splits");
        Check(AccountingSemantics.UnitField(msales) != null,
            "bughunt-db1707: کیلو/کارتن still splits");
    }

    private static void DerivedUsdAndPercentFormat()
    {
        // MoneyDecimals already rounds a bare-label formula derived
        // from USD inputs to cents, but NumberFormatFor read only
        // the field's own heading: مجموع = {qty}*{rate (دالر)}
        // displayed as a plain integer, hiding the cents it stored.
        // And a percent formula whose heading also names a currency
        // (فیصدی تخفیف (دالر)) wore the USD money format, so 0.1
        // showed as $0.10 instead of 10.0%.
        var spec = Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""qty"",""label"":""مقدار"",""type"":""number""}," +
            @"{""key"":""rate"",""label"":""نرخ (دالر)"",""type"":""money""}," +
            @"{""key"":""total"",""label"":""مجموع"",""type"":""formula""," +
            @"""formula"":""{qty}*{rate}"",""total"":true}," +
            @"{""key"":""balance"",""label"":""باقی‌مانده"",""type"":""formula""," +
            @"""formula"":""{total}-{rate}"",""total"":true}," +
            @"{""key"":""discount_pct"",""label"":""فیصدی تخفیف (دالر)""," +
            @"""type"":""formula"",""formula"":""{rate}/{total}""}]," +
            @"""rows"":[{""qty"":2,""rate"":10.25}]}]}",
            "bughunt-db1707: derived USD spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        Check(DatabaseCompiler.NumberFormatFor(spec, sales,
                  sales.Field("total")) == DesignSystem.MoneyFormatUsdFa,
            "bughunt-db1707: bare derived USD total wears USD format",
            DatabaseCompiler.NumberFormatFor(spec, sales,
                sales.Field("total")));
        Check(DatabaseCompiler.NumberFormatFor(spec, sales,
                  sales.Field("balance")) == DesignSystem.MoneyFormatUsdFa,
            "bughunt-db1707: two-hop derived USD balance keeps cents",
            DatabaseCompiler.NumberFormatFor(spec, sales,
                sales.Field("balance")));
        Check(DatabaseCompiler.NumberFormatFor(spec, sales,
                  sales.Field("discount_pct")) == DesignSystem.PercentFormat,
            "bughunt-db1707: percent formula never wears money format",
            DatabaseCompiler.NumberFormatFor(spec, sales,
                sales.Field("discount_pct")));
    }

    private static void AggregateMoneySemantics()
    {
        // An aggregate balance (opening USD debt - SUMIF payments)
        // has no Formula text, so IsMoneyLike's formula-dependency
        // walk never ran: the bare-label balance was not money,
        // MoneyDecimals was null (no cent rounding) and totals
        // could sum it across currencies / display it as integer.
        var spec = Parse(
            @"{""title"":""قرض"",""language"":""fa"",""entities"":[" +
            @"{""key"":""customers"",""sheet"":""مشتریان"",""title"":""مشتریان"",""fields"":[" +
            @"{""key"":""name"",""label"":""نام"",""type"":""text""}," +
            @"{""key"":""opening"",""label"":""قرض اول (دالر)"",""type"":""money""}," +
            @"{""key"":""balance"",""label"":""باقی‌مانده"",""type"":""formula""," +
            @"""total"":true,""aggregate"":{""baseField"":""opening""," +
            @"""selfMatchField"":""name"",""terms"":[{""entity"":""payments""," +
            @"""matchField"":""customer"",""valueField"":""amount"",""sign"":-1}]}}]," +
            @"""rows"":[{""name"":""احمد"",""opening"":100.25}]}," +
            @"{""key"":""payments"",""sheet"":""پرداخت"",""title"":""پرداخت"",""fields"":[" +
            @"{""key"":""customer"",""label"":""مشتری"",""type"":""text""}," +
            @"{""key"":""amount"",""label"":""مبلغ (دالر)"",""type"":""money""}]," +
            @"""rows"":[{""customer"":""احمد"",""amount"":40.10}]}]}",
            "bughunt-db1707: aggregate money spec parses");
        if (spec == null) return;
        var customers = spec.Entity("customers");
        var balance = customers.Field("balance");
        Check(AccountingSemantics.IsMoneyLike(customers, balance),
            "bughunt-db1707: aggregate balance over USD base is money");
        Check(AccountingSemantics.MoneyDecimals(customers, balance) == 2,
            "bughunt-db1707: aggregate USD balance rounds to cents",
            Convert.ToString(
                AccountingSemantics.MoneyDecimals(customers, balance)));
        Check(DatabaseCompiler.NumberFormatFor(spec, customers, balance) ==
              DesignSystem.MoneyFormatUsdFa,
            "bughunt-db1707: aggregate USD balance wears USD format",
            DatabaseCompiler.NumberFormatFor(spec, customers, balance));
    }

    private static void WordBiJournalSnapshot()
    {
        // Journal paragraph snapshot captured only the Latin font;
        // Reject copied Latin values into NameBi/SizeBi/BoldBi, so
        // a restored Dari paragraph (B Nazanin 14 bold) came back
        // Calibri 11 not-bold while revert reported success.
        string journal = File.ReadAllText(
            "src/OMNIX.Core/Tools/ChangeJournal.cs");
        string adapter = File.ReadAllText(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(journal.Contains("WordParaFontNameBi") &&
              journal.Contains("WordParaFontSizeBi") &&
              journal.Contains("WordParaFontBoldBi"),
            "bughunt-db1707: snapshot schema carries Bi font");
        Check(adapter.Contains("WordParaFontNameBi = range.Font.NameBi") &&
              adapter.Contains("WordParaFontSizeBi = range.Font.SizeBi") &&
              adapter.Contains("WordParaFontBoldBi = range.Font.BoldBi"),
            "bughunt-db1707: capture reads Bi font from range");
        string flat = System.Text.RegularExpressions.Regex.Replace(
            adapter, @"\s+", " ");
        Check(flat.Contains(
                  "restored.Font.NameBi = snapshot.WordParaFontNameBi") &&
              flat.Contains(
                  "restored.Font.SizeBi = (float)snapshot.WordParaFontSizeBi") &&
              flat.Contains(
                  "restored.Font.BoldBi = snapshot.WordParaFontBoldBi"),
            "bughunt-db1707: restore writes Bi from captured Bi");
        // Partial-failure copy must keep the Bi fields too.
        var snap = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordRangeText,
            BeforeText = "old", AfterText = "new",
            HasWordParaState = true
        };
        var nameBi = typeof(JournalSnapshot).GetField("WordParaFontNameBi");
        Check(nameBi != null,
            "bughunt-db1707: WordParaFontNameBi field exists");
        if (nameBi != null)
        {
            nameBi.SetValue(snap, "B Nazanin");
            var partial = snap.ForPartialFailure();
            Check((string)nameBi.GetValue(partial) == "B Nazanin",
                "bughunt-db1707: partial copy keeps Bi font name");
        }
    }

    private static void WordNullText()
    {
        // content_control.set_text with absent/null text silently
        // cleared the control (only explicit "" is the intentional
        // clear) — same class fixed for PPT footer/title in db1607.
        // Even-page header/footer preview accepted null while apply
        // refuses: preview promised what apply would reject.
        Check(Throws(() => WordLane.PreviewText(
                  "content_control.set_text",
                  JObject.Parse(@"{""titleOrTag"":""X""}"))),
            "bughunt-db1707: content control absent text refused");
        Check(Throws(() => WordLane.PreviewText(
                  "content_control.set_text",
                  JObject.Parse(@"{""titleOrTag"":""X"",""text"":null}"))),
            "bughunt-db1707: content control null text refused");
        Check(WordLane.PreviewText("content_control.set_text",
                  JObject.Parse(@"{""titleOrTag"":""X"",""text"":""""}"))
              .Contains("content control"),
            "bughunt-db1707: explicit empty clear still previews");
        Check(Throws(() => WordLane.PreviewText(
                  "header.even_page",
                  JObject.Parse(@"{""text"":null}"))),
            "bughunt-db1707: even-page header null text refused");
        string lane = File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        int at = lane.LastIndexOf("content_control.set_text",
            StringComparison.Ordinal);
        Check(at >= 0 && lane.Substring(at,
                  Math.Min(1200, lane.Length - at))
              .Contains("RequiredText"),
            "bughunt-db1707: content control apply requires text");
    }

    private static void WordJournalIndexParse()
    {
        // Apply accepts Persian-digit / "2.0" paragraph and table
        // indices, but journal snapshot capture used int.TryParse:
        // "۲" failed, index stayed 0 and the snapshot was silently
        // dropped — no Reject for the localized shape.
        string adapter = File.ReadAllText(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(!adapter.Contains(
                  "int.TryParse(Convert.ToString(args[\"paragraph\"])") &&
              !adapter.Contains(
                  "int.TryParse(Convert.ToString(args[\"row\"])") &&
              !adapter.Contains(
                  "int.TryParse(Convert.ToString(args[\"column\"])"),
            "bughunt-db1707: snapshot capture uses digit-aware parse");
        Check(adapter.Contains("ParagraphIndex(args)") ||
              adapter.Contains("TryParseIntArg"),
            "bughunt-db1707: capture shares apply-side index parser");
    }

    private static void DimensionChoicesOnly()
    {
        // Dimension detection demanded a canonical key/label:
        // pay_currency labelled نوع پرداخت with افغانی/دالر choices
        // was not a dimension, so totals added 1000 AFN + 10 USD.
        // Two unambiguous known currencies/units in the choices
        // are sufficient on their own; نقد/قرضی names none.
        var spec = Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""pay_currency"",""label"":""نوع پرداخت"",""type"":""choice""," +
            @"""choices"":[""افغانی"",""دالر""]}," +
            @"{""key"":""unit_type"",""label"":""نوع پیمانه"",""type"":""choice""," +
            @"""choices"":[""کیلوگرام"",""کارتن""]}," +
            @"{""key"":""qty"",""label"":""مقدار"",""type"":""number"",""total"":true}," +
            @"{""key"":""amount"",""label"":""مبلغ"",""type"":""money"",""total"":true}]," +
            @"""rows"":[{""pay_currency"":""افغانی"",""unit_type"":""کیلوگرام""," +
            @"""qty"":2,""amount"":1000}," +
            @"{""pay_currency"":""دالر"",""unit_type"":""کارتن"",""qty"":3,""amount"":10}]}]}",
            "bughunt-db1707: choices-only dimension spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        Check(AccountingSemantics.CurrencyField(sales) != null &&
              AccountingSemantics.CurrencyField(sales).Key == "pay_currency",
            "bughunt-db1707: افغانی/دالر choices alone are a dimension");
        Check(AccountingSemantics.UnitField(sales) != null &&
              AccountingSemantics.UnitField(sales).Key == "unit_type",
            "bughunt-db1707: کیلوگرام/کارتن choices alone are a dimension");
    }

    private static void PercentTotalGuard()
    {
        // total:true / summary sum on a فیصدی field summed the
        // fractions: 80% + 90% showed مجموع 170.0%.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            @"{""title"":""حاضری"",""language"":""fa"",""entities"":[" +
            @"{""key"":""attendance"",""sheet"":""حاضری"",""title"":""حاضری"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""present"",""label"":""روزهای حاضر"",""type"":""number""}," +
            @"{""key"":""days"",""label"":""روزهای کاری"",""type"":""number""}," +
            @"{""key"":""pct"",""label"":""فیصدی حاضری"",""type"":""formula""," +
            @"""formula"":""{present}/{days}"",""total"":true}]," +
            @"""rows"":[{""present"":8,""days"":10}]}]}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("percent")),
            "bughunt-db1707: total:true on فیصدی field refused",
            string.Join("; ", errors));

        var badSum = DatabaseSpecParser.Parse(
            @"{""title"":""حاضری"",""language"":""fa"",""entities"":[" +
            @"{""key"":""attendance"",""sheet"":""حاضری"",""title"":""حاضری"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""pct"",""label"":""فیصدی حاضری"",""type"":""number""}]," +
            @"""rows"":[{""pct"":0.8}]}]," +
            @"""summary"":{""sheet"":""گزارش"",""title"":""گزارش"",""metrics"":[" +
            @"{""label"":""مجموع فیصدی"",""entity"":""attendance""," +
            @"""field"":""pct"",""aggregate"":""sum""}]}}",
            out errors);
        Check(badSum == null && errors.Any(e => e.Contains("percent")),
            "bughunt-db1707: summary sum on فیصدی field refused",
            string.Join("; ", errors));
    }

    private static void PptJournalGuards()
    {
        // (1) Table revert restores all sizes, but banding/add/
        // delete expectations left sizes null (unguarded): a later
        // user column resize was silently erased by Reject.
        var before = new JournalPptTableState
        {
            Rows = 2, Columns = 2,
            CellTexts = new List<string> { "a", "b", "c", "d" },
            RowHeights = new List<double> { 20, 20 },
            ColumnWidths = new List<double> { 100, 100 },
            HorzBanding = 1, VertBanding = 0, FirstRow = 1,
            LastRow = 0, FirstColumn = 0, LastColumn = 0
        };
        var after = PowerPointFidelity.ExpectedTableAfter(before,
            "table.banding", JObject.Parse(@"{""horizontal"":false}"));
        var live = PowerPointFidelity.CloneTable(after);
        live.ColumnWidths = new List<double> { 150, 100 };
        Check(!PowerPointFidelity.GuardMatchesTable(live, after),
            "bughunt-db1707: banding guard refuses later resize");
        var afterAdd = PowerPointFidelity.ExpectedTableAfter(before,
            "table.add_row", new JObject());
        var liveAdd = PowerPointFidelity.CloneTable(afterAdd);
        liveAdd.ColumnWidths = new List<double> { 150, 100 };
        Check(!PowerPointFidelity.GuardMatchesTable(liveAdd, afterAdd),
            "bughunt-db1707: add-row guard refuses later resize");
        Check(PowerPointFidelity.GuardMatchesTable(
                  PowerPointFidelity.CloneTable(afterAdd), afterAdd),
            "bughunt-db1707: untouched add-row still reverts");

        // (2) Invisible-only footer/alt/title apply as a clear,
        // but the journal expected the raw invisible string:
        // Reject was dead on an untouched change.
        var slideBefore = new JournalPptSlideState
        { FooterText = "old", FooterVisible = 1 };
        var slideAfter = PowerPointFidelity.ExpectedSlideAfter(
            slideBefore, "slide.footer",
            JObject.Parse(@"{""text"":""\u200b""}"));
        Check(slideAfter.FooterText == "" &&
              slideAfter.FooterVisible == 0,
            "bughunt-db1707: invisible footer expectation is clear",
            slideAfter.FooterText + "/" + slideAfter.FooterVisible);
        var shapeBefore = new JournalPptShapeState
        {
            AlternativeText = "old", ChartHasTitle = 1,
            ChartTitle = "old"
        };
        var altAfter = PowerPointFidelity.ExpectedShapeAfter(
            shapeBefore, "shape.alt_text",
            JObject.Parse(@"{""altText"":""\u200b""}"));
        Check(altAfter.AlternativeText == "",
            "bughunt-db1707: invisible alt expectation is clear");
        var chartAfter = PowerPointFidelity.ExpectedShapeAfter(
            shapeBefore, "chart.title",
            JObject.Parse(@"{""title"":""\u200b""}"));
        Check(chartAfter.ChartHasTitle == 0 &&
              chartAfter.ChartTitle == "",
            "bughunt-db1707: invisible chart title expectation clears");

        // (3) No-fill/background colour is null on both sides;
        // TextEquals required non-empty, so a correct Reject
        // reported read-back failure and could never retry.
        var bg = new JournalPptShapeState
        { FillType = 5, FillColorOle = null };
        Check(PowerPointFidelity.ShapeFieldEquals(bg,
                  PowerPointFidelity.CloneShape(bg), "FillColorOle"),
            "bughunt-db1707: background fill colour equals itself");
        var slideBg = new JournalPptSlideState
        {
            FollowMasterBackground = 0, BackgroundFillType = 5,
            BackgroundColorOle = null
        };
        Check(PowerPointFidelity.GuardMatchesSlide(
                  PowerPointFidelity.CloneSlide(slideBg), slideBg,
                  PowerPointFidelity.SlideChangedFields(
                      "slide.background")),
            "bughunt-db1707: background slide read-back matches");
    }
}
