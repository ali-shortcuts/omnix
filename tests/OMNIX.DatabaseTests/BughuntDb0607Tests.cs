using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 740e572, cycle
// 2026-12-24 06:07 Kabul): Jalali cell validation SEARCH wildcards,
// aggregate SUMIFS operator-prefixed item names, sheet.heading
// falsely replay-safe, validation.list source Excel rejects,
// currency format substring collisions, id summed as a number.
internal static class BughuntDb0607Tests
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

    private static string AllArgs(CompiledDatabasePlan plan)
    {
        return string.Join(" ", plan.Stages.Select(
            st => st.Args.ToString(Newtonsoft.Json.Formatting.None)));
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        JalaliWildcardBypass();
        AggregateOperatorCriteria();
        ReplaySafety();
        ValidationListSource();
        CurrencyFormatSubstrings();
        IdNotSummable();
        LivePullAndSnapshotGuards();
        DepartedStatusExcluded();
        LookupIdAndFormulaTotal();
        SummaryComputedCriteria();
        NotesBelowUnitTotals();
        JournalArgParity();
        ZwnjRoutePreserved();
        PreviewApplyRangeParity();
    }

    private static void JalaliWildcardBypass()
    {
        // SEARCH treats ?/* in the find text as wildcards, so a typed
        // 1403/07/3? computed day 30 and passed validation as text.
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"docs\",\"sheet\":\"اسناد\",\"title\":\"اسناد\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"doc_date\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}]," +
            "\"rows\":[{\"name\":\"مکتوب\",\"doc_date\":\"1403/07/15\"}]}]}",
            "bughunt-db0607: jalali spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        string args = AllArgs(plan);
        // Union with HEAD (db2207/e211): the readable exact check
        // (~5,400 chars, db0607 helper-column form) exceeds Excel's
        // 255-char validation Formula1 cap, so HEAD's compact
        // <=255 TEXT-round-trip rule is the validation formula and
        // no helper column/stages are emitted. Wildcards still
        // fail: 1403/07/3? never reformats to itself, and there is
        // no SEARCH anywhere in the plan.
        Check(!args.Contains("SEARCH(") &&
              args.Contains("TEXT(--SUBSTITUTE("),
            "bughunt-db0607: jalali validation digit-exact, no SEARCH wildcards");
        var validation = plan.Stages.FirstOrDefault(
            s => s.Id == "db-validate-docs-doc_date");
        Check(validation != null &&
              ((string)validation.Args["args"]["formula"]).Length <= 255,
            "bughunt-db0607: jalali validation formula within 255 cap",
            validation == null ? "no stage"
                : (string)validation.Args["args"]["formula"]);
        // Every column shape stays within the cap, widest included.
        Check(new[] { "A", "Z", "AA", "AZ", "BL", "AAA", "XFD" }
                .All(col => FormulaCatalog
                    .JalaliDateValidationRule(col, 5).Length <= 255),
            "bughunt-db0607: jalali rule <=255 for A..XFD columns");
        // Leap-shift flip exact at the cycle-shift years: the
        // "-17)<1" form misjudged 1503 (leap) and 1535 (common).
        string rule = FormulaCatalog.JalaliDateValidationRule("B", 5);
        Check(rule.Contains("-16.5)<1") &&
              rule.Contains("\\/00\\/"),
            "bughunt-db0607: jalali leap-shift + single-backslash TEXT format",
            rule);
        Check(plan.Stages.Any(
                s => s.Id == "db-jalali-docs-doc_date"),
            "bughunt-db0607: jalali highlight stage exists");
        Check(Throws(() =>
                OfficeWriteSafety.ValidateValidationCustomFormula(
                    "=" + new string('1', 300))),
            "bughunt-db0607: over-255 custom validation refused at preview");
    }

    private static void AggregateOperatorCriteria()
    {
        // Item named ">30" / "=برنج": SUMIFS read the cell criteria as
        // a comparison operator, so stock summed other items' rows.
        // Literal criteria already force exact match with "=" prefix;
        // cell criteria must too.
        string criteria = FormulaCatalog.ExactSumIfsCriteria("$B5");
        Check(criteria.Contains("\"=\"&"),
            "bughunt-db0607: SUMIFS cell criteria forces exact match",
            criteria);
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"name\":\">30\",\"opening_stock\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"good\":\">30\",\"qty\":5}]}]}",
            "bughunt-db0607: operator-name stock spec parses");
        if (spec == null) return;
        string args = AllArgs(DatabaseCompiler.Compile(spec));
        Check(args.Contains("SUMIFS(") && args.Contains("\\\"=\\\"&"),
            "bughunt-db0607: compiled stock SUMIFS criteria is exact-match");
    }

    private static void ReplaySafety()
    {
        // sheet.heading refuses a non-empty target, so re-applying a
        // landed heading always throws: it is not replay-safe.
        var stage = new CompiledStage
        {
            Tool = "execute_office_capability",
            Args = new JObject { ["capability"] = "sheet.heading" }
        };
        Check(!StageRunner.IsReplaySafe(stage),
            "bughunt-db0607: sheet.heading is not replay-safe");
        stage.Args["capability"] = "validation.list";
        Check(StageRunner.IsReplaySafe(stage),
            "bughunt-db0607: validation.list stays replay-safe");
    }

    private static void ValidationListSource()
    {
        // Excel caps validation Formula1 at 255 chars; the guard
        // allowed 1000, so preview approved what Apply rejected.
        Check(Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                new string('a', 300))),
            "bughunt-db0607: over-255 literal list refused at preview");
        Check(Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "=My Sheet!$A$1:$A$9")),
            "bughunt-db0607: unquoted sheet name with space refused");
        Check(Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "=1403!$A$1:$A$9")),
            "bughunt-db0607: unquoted digit-led sheet name refused");
        Check(Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "=XFE1:XFE9")),
            "bughunt-db0607: out-of-grid column refused");
        Check(Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "=A1048577:A1048585")),
            "bughunt-db0607: out-of-grid row refused");
        Check(Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "=R1C1")),
            "bughunt-db0607: R1C1 is not a named range");
        Check(!Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "='My Sheet'!$A$1:$A$9")),
            "bughunt-db0607: quoted sheet range still allowed");
        Check(!Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "='فهرست‌ها'!$A$5:$A$20")),
            "bughunt-db0607: quoted Persian sheet range still allowed");
        Check(!Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                "افغانی,دالر,کلدار")),
            "bughunt-db0607: short literal list still allowed");
    }

    private static void CurrencyFormatSubstrings()
    {
        var spec = new DatabaseSpec { Language = "fa" };
        // دالر کانادایی is not USD: labelling its totals plain دالر
        // mixes it with USD totals the split exists to separate.
        Check(DesignSystem.MoneyFormatForCurrency(
                spec, "دالر کانادایی") == null,
            "bughunt-db0607: Canadian dollar not labelled USD");
        Check(DesignSystem.MoneyFormatForCurrency(
                spec, "دالر") == DesignSystem.MoneyFormatUsdFa,
            "bughunt-db0607: plain دالر still USD format");
        // "european" contains "eur": an AFN money column lost its
        // افغانی format to a substring collision.
        string format = DesignSystem.NumberFormatFor(spec, new DbField
        {
            Key = "european_goods_price",
            Label = "قیمت اجناس اروپایی",
            Type = "money"
        });
        Check(format.Contains("افغانی"),
            "bughunt-db0607: european_goods_price keeps AFN format", format);
        string euro = DesignSystem.NumberFormatFor(spec, new DbField
        {
            Key = "amount_eur",
            Label = "مبلغ (EUR)",
            Type = "money"
        });
        Check(!euro.Contains("افغانی"),
            "bughunt-db0607: amount_eur still not AFN format", euro);
    }

    private static void IdNotSummable()
    {
        // Summary sum over id was already refused; aggregate and
        // sumif summed the row-number sequence the same way.
        List<string> errors;
        var aggregate = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":{\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"id\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"name\":\"برنج\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":5}]}]}",
            out errors);
        Check(aggregate == null &&
              errors.Any(e => e.Contains("valueField")),
            "bughunt-db0607: aggregate cannot sum id field",
            string.Join("; ", errors));
        var sumif = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"لغو\"]}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"status\":\"تکمیل\",\"amount\":100}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"مجموع\",\"entity\":\"sales\",\"aggregate\":\"sumif\"," +
            "\"field\":\"status\",\"criteria\":\"تکمیل\",\"sumField\":\"id\"}]}}",
            out errors);
        Check(sumif == null && errors.Any(e => e.Contains("sumField") || e.Contains("auto id sequence")), // HEAD wording
            "bughunt-db0607: summary sumif cannot sum id field",
            string.Join("; ", errors));
    }

    private static void LivePullAndSnapshotGuards()
    {
        // type:"number" + money label live pull feeding a total is
        // the نرخ ثابت violation the money-typed form already refused.
        List<string> errors;
        var live = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"sell_price\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"rate\",\"label\":\"نرخ (افغانی)\",\"type\":\"number\",\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"sell_price\"}}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\",\"formula\":\"{qty}*{rate}\",\"total\":true}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":2}]}]}",
            out errors);
        Check(live == null && errors.Any(e => e.Contains("snapshotFrom")),
            "bughunt-db0607: number-typed live money pull refused",
            string.Join("; ", errors));
        // alsoMatchField on snapshotFrom was silently ignored.
        var also = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"sell_price\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"rate\",\"label\":\"نرخ ثابت (افغانی)\",\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"sell_price\",\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\"}}]," +
            "\"rows\":[{\"good\":\"برنج\"}]}]}",
            out errors);
        Check(also == null &&
              errors.Any(e => e.Contains("alsoMatchField")),
            "bughunt-db0607: snapshot alsoMatchField not silently ignored",
            string.Join("; ", errors));
    }

    private static void DepartedStatusExcluded()
    {
        var excluded = AccountingSemantics.ExcludedValuesFor(
            new DbField
            {
                Key = "status", Label = "حالت", Type = "choice",
                Choices = new List<string>
                    { "فعال", "رخصتی", "منفک", "تقاعدی", "ترک وظیفه" }
            });
        Check(excluded.Contains("منفک") && excluded.Contains("تقاعدی") &&
              excluded.Contains("ترک وظیفه") &&
              !excluded.Contains("فعال") && !excluded.Contains("رخصتی"),
            "bughunt-db0607: departed staff excluded from totals",
            string.Join(",", excluded));
    }

    private static void LookupIdAndFormulaTotal()
    {
        List<string> errors;
        var lookup = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"students\",\"sheet\":\"شاگردان\",\"title\":\"شاگردان\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}]," +
            "\"rows\":[{\"name\":\"احمد\"}]}," +
            "{\"key\":\"payments\",\"sheet\":\"پرداخت\",\"title\":\"پرداخت\",\"fields\":[" +
            "{\"key\":\"student\",\"label\":\"شاگرد\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"students\",\"field\":\"id\"}}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"student\":\"1\",\"amount\":100}]}]}",
            out errors);
        Check(lookup == null && errors.Any(e =>
                e.Contains("id sequence") || e.Contains("is numeric (id)")),
            "bughunt-db0607: lookup on id sequence refused",
            string.Join("; ", errors));
        var total = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{\"key\":\"items\"," +
            "\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"seq\",\"label\":\"شماره\",\"type\":\"formula\",\"formula\":\"{id}\",\"total\":true}]," +
            "\"rows\":[{\"name\":\"برنج\"}]}]}",
            out errors);
        Check(total == null && errors.Any(e => e.Contains("{id}")),
            "bughunt-db0607: total over {id} formula refused",
            string.Join("; ", errors));
    }

    private static void SummaryComputedCriteria()
    {
        // countif/sumif on an autoFrom province: expected check must
        // evaluate the pull (2 / 300), not read the absent token as 0.
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"customers\",\"sheet\":\"مشتریان\",\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"province\",\"label\":\"ولایت\",\"type\":\"text\"}]," +
            "\"rows\":[{\"name\":\"احمد\",\"province\":\"کابل\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"customer\",\"label\":\"مشتری\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"customers\",\"field\":\"name\"}}," +
            "{\"key\":\"province\",\"label\":\"ولایت\",\"type\":\"text\",\"autoFrom\":{\"entity\":\"customers\",\"matchField\":\"name\",\"valueField\":\"province\"}}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"customer\":\"احمد\",\"amount\":100}," +
            "{\"customer\":\"احمد\",\"amount\":200}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"تعداد کابل\",\"entity\":\"sales\",\"aggregate\":\"countif\",\"field\":\"province\",\"criteria\":\"کابل\"}," +
            "{\"label\":\"مجموع کابل\",\"entity\":\"sales\",\"aggregate\":\"sumif\",\"field\":\"province\",\"criteria\":\"کابل\",\"sumField\":\"amount\"}]}}",
            "bughunt-db0607: computed-criteria summary spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        Check(summary != null, "bughunt-db0607: summary stage exists");
        if (summary == null) return;
        string checks = summary.Checks.ToString(
            Newtonsoft.Json.Formatting.None);
        Check(checks.Contains("\"value\":2") &&
              checks.Contains("\"value\":300"),
            "bughunt-db0607: computed criteria expected 2/300, not 0",
            checks);
    }

    private static void NotesBelowUnitTotals()
    {
        // Grocery-shaped: quantity total split by unit (many rows)
        // plus money total; notes must sit below ALL totals rows.
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{\"key\":\"goods\"," +
            "\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"کیلو\",\"سیر\",\"کارتن\",\"دانه\"]}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"name\":\"برنج\",\"unit\":\"کیلو\",\"qty\":10,\"amount\":1000}]}]}",
            "bughunt-db0607: unit totals spec parses");
        if (spec == null) return;
        var entity = spec.Entity("goods");
        var design = DesignSystem.SheetDesign(
            spec, "data", entity.Title, entity.Fields, 204);
        int totalsRow = (int)design["totalsRow"]["row"];
        int totalsRows = (int)design["totalsRow"]["rows"];
        int notesRow = (int)design["notes"]["row"];
        // general money row + 4 unit rows + blank unit row = 6
        Check(totalsRows == 6 && notesRow > totalsRow + totalsRows - 1,
            "bughunt-db0607: notes below unit-split totals",
            "totals " + totalsRow + "+" + totalsRows +
            " notes " + notesRow);
    }

    private static void JournalArgParity()
    {
        // Raw journal args: Persian digits / "1" bool / explicit null
        // must parse exactly as the executor parsed them.
        var before = new JournalPptShapeState
            { Left = 50, FontSize = 24, Bold = 1 };
        var after = PowerPointFidelity.ExpectedShapeAfter(
            before, "shape.position",
            JObject.Parse("{\"left\":\"۱۲\"}"));
        Check(after != null && after.Left == 12,
            "bughunt-db0607: journal expected-after parses Persian digits");
        var fields = PowerPointFidelity.ShapeChangedFields(
            "shape.format",
            JObject.Parse(
                "{\"fillColor\":\"#FF0000\",\"fontSize\":null,\"bold\":null}"));
        Check(!fields.Contains("FontSize") && !fields.Contains("Bold") &&
              fields.Contains("FillColorOle"),
            "bughunt-db0607: null args are not changed fields",
            string.Join(",", fields));
        var boldAfter = PowerPointFidelity.ExpectedShapeAfter(
            before, "text.font", JObject.Parse("{\"bold\":\"0\"}"));
        Check(boldAfter != null && boldAfter.Bold == 0,
            "bughunt-db0607: journal expected-after parses bool 0");
    }

    private static void ZwnjRoutePreserved()
    {
        var route = IntentRouter.TryRoute("PowerPoint",
            "اسلاید جدید اضافه کن با عنوان «می‌شود»", null, null, 1);
        Check(route != null &&
              route.ArgumentsJson.Contains("می‌شود"),
            "bughunt-db0607: routed slide title keeps ZWNJ",
            route == null ? "no route" : route.ArgumentsJson);
    }

    private static void PreviewApplyRangeParity()
    {
        // Preview must refuse what Apply's 10,000-cell cap refuses.
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "validation.list",
                JObject.Parse(
                    "{\"address\":\"A:A\",\"source\":\"a,b\"}"))),
            "bughunt-db0607: whole-column validation refused at preview");
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "filter.apply",
                JObject.Parse("{\"address\":\"A1:Z1000\",\"field\":1}"))),
            "bughunt-db0607: oversized filter range refused at preview");
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "range.copy",
                JObject.Parse(
                    "{\"address\":\"A1:B2\",\"destinationAddress\":\"A:A\"}"))),
            "bughunt-db0607: range.copy whole-column destination refused");
        Check(!Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "range.copy",
                JObject.Parse(
                    "{\"address\":\"A1:B2\",\"destinationAddress\":\"D1\"}"))),
            "bughunt-db0607: range.copy single-cell destination allowed");
    }
}
