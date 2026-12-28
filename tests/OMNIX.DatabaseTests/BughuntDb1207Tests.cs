using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base ddecac0, cycle
// 2026-12-24 12:07 Kabul). COM-bound fixes are source contracts,
// as in previous shards. Where final already had a stronger form
// (CapabilityArgs.Has null semantics, ambiguity-checked shape
// resolver, rollback of every slide), assertions check that.
internal static class BughuntDb1207Tests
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
        NumericTextKeys();
        SnapshotPersianPrice();
        LongKeyCitation();
        LocalizedSummaryCriteria();
        EuroMoneyDecimals();
        WordStyleNullsAndBi();
        WordTemplateBiSize();
        ComboBoxFreeText();
        FindReplaceBoolArg();
        PptExtensionsShapeIndex();
        PptTextFontComplexScript();
        PptRtlDirectionOnCreate();
        TransitionRollbackTouched();
        FinalVerifyExceptionJournal();
    }

    private static void NumericTextKeys()
    {
        // Excel *IF(S) criteria "=001" also matches text "1" and
        // numeric 1: stock for code 001 deducted BOTH sales.
        var spec = Parse(
            "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"code\",\"label\":\"کود\",\"type\":\"text\",\"unique\":true}," +
            "{\"key\":\"opening\",\"label\":\"موجودی اول\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"code\",\"terms\":[" +
            "{\"entity\":\"goods\",\"matchField\":\"code\",\"valueField\":\"opening\",\"sign\":1}," +
            "{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"code\":\"001\",\"opening\":10},{\"code\":\"1\",\"opening\":20}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"good\",\"label\":\"کود جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"good\":\"001\",\"qty\":3},{\"good\":\"1\",\"qty\":4}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"کود 001\",\"entity\":\"goods\",\"field\":\"code\"," +
            "\"criteria\":\"001\",\"aggregate\":\"countif\"}]}}",
            "bughunt-db1207: numeric-text code spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var agg = plan.Stages.FirstOrDefault(
            s => s.Id == "db-aggregate-goods-stock");
        string formula = agg == null ? "" : (string)agg.Args["formula"];
        Check(formula.Contains("SUMPRODUCT(") &&
              formula.Contains("VALUE($B5)"),
            "bughunt-db1207: numeric-looking key uses SUMPRODUCT twin",
            formula);
        double expected;
        var goods = spec.Entity("goods");
        Check(DatabaseCompiler.TryEvaluateFormula(spec, goods,
                goods.Field("stock"), goods.Rows[0], out expected) &&
              expected == 7,
            "bughunt-db1207: code 001 stock is 7 not 3",
            expected.ToString());
        var unique = plan.Stages.FirstOrDefault(
            s => s.Id.StartsWith("ds-unique-"));
        Check(unique != null &&
              unique.Args.ToString().Contains("SUMPRODUCT("),
            "bughunt-db1207: unique CF exact for numeric-looking text",
            unique == null ? "no stage" : unique.Args.ToString());
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        string rows = summary == null ? "" : summary.Args["rows"].ToString();
        Check(rows.Contains("SUMPRODUCT(") && rows.Contains("\\\"001\\\""),
            "bughunt-db1207: summary countif exact for code 001", rows);
        var check = summary == null ? null : summary.Checks
            .OfType<JObject>().FirstOrDefault(
                c => (string)c["kind"] == "formula");
        Check(check != null && (double)check["value"] == 1,
            "bughunt-db1207: summary code 001 expected value 1",
            check == null ? "no check" : check.ToString());
    }

    private static void SnapshotPersianPrice()
    {
        // sell_price "۵۰۰" (Persian digits) coerced to 500 only
        // AFTER snapshot fill ran, leaving نرخ ثابت blank.
        var spec = Parse(
            "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"نرخ فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"sell_price\":\"۵۰۰\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (افغانی)\"," +
            "\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\"," +
            "\"matchField\":\"name\",\"valueField\":\"sell_price\"}}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}*{unit_price}\"}]," +
            "\"rows\":[{\"item\":\"برنج\",\"qty\":2}]}]}",
            "bughunt-db1207: persian-price snapshot spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        var token = sales.Rows[0]["unit_price"];
        Check(token != null && token.Type != JTokenType.Null &&
              (double)token == 500,
            "bughunt-db1207: snapshot fills from Persian-digit price",
            sales.Rows[0].ToString());
    }

    private static void LongKeyCitation()
    {
        // Legal 38-char entity key: create stage id is hash-renamed
        // past 40 chars, citations looked it up by the raw id and
        // the table (and its Reject sheet) vanished.
        var spec = Parse(
            "{\"title\":\"جدول\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"a_very_long_entity_key_for_testing_123\"," +
            "\"sheet\":\"جدول\",\"title\":\"جدول\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]," +
            "\"rows\":[{\"name\":\"احمد\"}]}]}",
            "bughunt-db1207: long-key spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var citations = DatabaseCitations.Build(spec, plan);
        Check(citations.Any(c => c.Kind == CitationKind.Table &&
                c.Sheet == "جدول"),
            "bughunt-db1207: long-key table citation present",
            string.Join(",", citations.Select(c => c.Sheet + "/" + c.Kind)));
        int createIndex = plan.Stages.FindIndex(
            s => s.Tool == "create_data_table" &&
                 s.RevealSheet == "جدول");
        var partial = DatabaseCitations.Build(
            spec, plan, createIndex + 1);
        Check(partial.Any(c => c.Kind == CitationKind.Table &&
                c.Sheet == "جدول"),
            "bughunt-db1207: long-key partial citation present");
    }

    private static void LocalizedSummaryCriteria()
    {
        // Criteria "۵" passed dead-criteria validation (localized)
        // but compiled COUNTIF(days,"۵") with expected value 0.
        var spec = Parse(
            "{\"title\":\"حاضری\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"attendance\",\"sheet\":\"حاضری\",\"title\":\"حاضری\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"days\",\"label\":\"روزها\",\"type\":\"number\"}]," +
            "\"rows\":[{\"name\":\"احمد\",\"days\":5}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"پنج‌روزه‌ها\",\"entity\":\"attendance\"," +
            "\"field\":\"days\",\"criteria\":\"۵\"," +
            "\"aggregate\":\"countif\"}]}}",
            "bughunt-db1207: persian criteria spec parses");
        if (spec == null) return;
        Check(spec.Summary.Metrics[0].Criteria == "5",
            "bughunt-db1207: numeric criteria normalized to invariant",
            spec.Summary.Metrics[0].Criteria);
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        string rows = summary == null ? "" : summary.Args["rows"].ToString();
        // Typed criteria compile to the exact SUMPRODUCT twin
        // (db1137), not COUNTIF; criteria stays invariant "5".
        Check((rows.Contains("COUNTIF(") ||
               rows.Contains("SUMPRODUCT(")) &&
              rows.Contains("=5") && !rows.Contains("۵"),
            "bughunt-db1207: summary formula uses invariant criteria",
            rows);
        var check = summary == null ? null : summary.Checks
            .OfType<JObject>().FirstOrDefault(
                c => (string)c["kind"] == "formula");
        Check(check != null && (double)check["value"] == 1,
            "bughunt-db1207: persian criteria expected value 1",
            check == null ? "no check" : check.ToString());
    }

    private static void EuroMoneyDecimals()
    {
        // EUR/AED/GBP formula money rounded to whole units:
        // 1 x 10.5 EUR stored 11. تومان wore an افغانی format.
        var spec = Parse(
            "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"rate\",\"label\":\"نرخ فی واحد (یورو)\",\"type\":\"money\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع (یورو)\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}*{rate}\"}]," +
            "\"rows\":[{\"qty\":1,\"rate\":10.5}]}]}",
            "bughunt-db1207: euro spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        int? decimals = AccountingSemantics.MoneyDecimals(
            sales, sales.Field("total"));
        Check(decimals == 2,
            "bughunt-db1207: euro formula money keeps cents",
            decimals == null ? "null" : decimals.Value.ToString());
        double expected;
        Check(DatabaseCompiler.TryEvaluateFormula(spec, sales,
                sales.Field("total"), sales.Rows[0], out expected) &&
              Math.Abs(expected - 10.5) < 0.001,
            "bughunt-db1207: euro total evaluates 10.5",
            expected.ToString());
        var toman = new DbField
        {
            Key = "amount", Label = "مبلغ (تومان)", Type = "money"
        };
        string format = DesignSystem.NumberFormatFor(spec, toman);
        Check(format == null || !format.Contains("افغانی"),
            "bughunt-db1207: toman money never wears afghani format",
            format);
    }

    private static void WordStyleNullsAndBi()
    {
        // style.modify {"fontSize":null,"bold":null} applied the
        // fallbacks (11pt, not bold) instead of "not supplied";
        // rollback also missed SizeBi/BoldBi it had written.
        string lane = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        Check(!lane.Contains("a[\"fontSize\"] != null") &&
              !lane.Contains("a[\"bold\"] != null") &&
              !lane.Contains("a[\"spaceAfter\"] != null") &&
              lane.Contains("CapabilityArgs.Has(a, \"fontSize\")"),
            "bughunt-db1207: style.modify JSON null means not supplied");
        Check(lane.Contains("oldSizeBi") &&
              lane.Contains("oldBoldBi"),
            "bughunt-db1207: style rollback restores Bi size/bold");
    }

    private static void WordTemplateBiSize()
    {
        // Persian letter/minutes set Font.Size/Bold/NameBi but not
        // SizeBi/BoldBi: Dari kept the style's complex-script size.
        string lane = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        Check(lane.Contains("range.Font.SizeBi = design.FontSize") &&
              lane.Contains("range.Font.BoldBi ="),
            "bughunt-db1207: template sets complex-script size/bold");
    }

    private static void ComboBoxFreeText()
    {
        // Combo boxes allow typed values not in the list; only
        // drop-down lists must resolve an entry.
        string lane = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        Check(lane.Contains("TryResolveDropdownEntry") &&
              lane.Contains("wdContentControlComboBox"),
            "bughunt-db1207: combo box accepts free text");
        Check(WordLane.ResolveDropdownEntry(
                new List<string> { "Kabul", "Herat" },
                new List<string> { "Kabul", "Herat" }, "Kabul") == 0,
            "bughunt-db1207: dropdown entry still resolves");
    }

    private static void FindReplaceBoolArg()
    {
        // Snapshot BoolArg read wholeWord:1 as false while
        // preview/apply read true: guard hash for the wrong text.
        string adapter = Src("src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(adapter.Contains("CapabilityArgs.B(args, \"wholeWord\"") &&
              adapter.Contains("CapabilityArgs.B(args, \"matchCase\"") &&
              !adapter.Contains("BoolArg(args"),
            "bughunt-db1207: find/replace snapshot bool parity");
        var plan = WordReview.SimulateFindReplace(
            "cats cat", "cat", "dog", false, true);
        Check(plan.AfterPositions.Count == 1 &&
              plan.AfterText == "cats dog",
            "bughunt-db1207: whole-word simulation positions",
            plan.AfterText + " n=" + plan.AfterPositions.Count +
            " pos=" + string.Join(",", plan.AfterPositions));
    }

    private static void PptExtensionsShapeIndex()
    {
        // Fourth shape resolver still int.TryParse: shape "۲"
        // previewed shape 2, apply hunted a shape named ۲.
        string ext = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        Check(ext.Contains("ResolveShapeChecked(slide(),") &&
              ext.Contains("TryShapeIndex(name") &&
              !ext.Contains("int.TryParse(raw"),
            "bughunt-db1207: extensions shape resolver Persian index");
    }

    private static void PptTextFontComplexScript()
    {
        // text.font set only Font.Name: Persian runs kept the old
        // NameComplexScript while success was claimed, and the
        // journal guard never compared it.
        string ext = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        Check(ext.Contains("f.NameComplexScript=n"),
            "bughunt-db1207: text.font sets complex-script font");
        string fidelity = Src(
            "src/OMNIX.Core/Context/PowerPointFidelity.cs");
        Check(fidelity.Contains("\"FontNameComplexScript\"") &&
              fidelity.Contains("after.FontNameComplexScript"),
            "bughunt-db1207: journal tracks complex-script font");
        string adapter = Src(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        Check(adapter.Contains("state.FontNameComplexScript") &&
              adapter.Contains("Font.NameComplexScript ="),
            "bughunt-db1207: capture/restore complex-script font");
        var fields = PowerPointFidelity.ShapeChangedFields(
            "text.font", new JObject { ["name"] = "B Nazanin" });
        Check(fields.Contains("FontName") &&
              fields.Contains("FontNameComplexScript"),
            "bughunt-db1207: text.font changed fields include Bi font",
            string.Join(",", fields));
    }

    private static void PptRtlDirectionOnCreate()
    {
        // New Persian slides got right alignment but LTR paragraph
        // direction; table cells got neither, and the empty-table
        // design pass always planned the English font.
        string adapter = Src(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        Check(adapter.Contains("msoTextDirectionRightToLeft") &&
              adapter.Contains("ApplyCellTextDesign"),
            "bughunt-db1207: create path sets RTL direction");
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("ApplyCellTextDesign"),
            "bughunt-db1207: table.cell_text designs Persian cell");
    }

    private static void TransitionRollbackTouched()
    {
        // changedSlides++ ran after BOTH writes: a Duration throw
        // left that slide re-transitioned outside the rollback set
        // while the error claimed rollback.
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        int touched = ppt.IndexOf("touchedSlides++",
            StringComparison.Ordinal);
        int duration = ppt.IndexOf(
            "targetSlide.SlideShowTransition.Duration =",
            StringComparison.Ordinal);
        // Final rolls back EVERY slide, a superset of touched.
        Check(touched >= 0 && duration > touched &&
              ppt.Contains("touchedSlides + \" of \""),
            "bughunt-db1207: transition rollback covers touched slide");
    }

    private static void FinalVerifyExceptionJournal()
    {
        // Final VerifyAllAsync throwing (non-cancel) escaped
        // build_database: created sheets got no journal entry and
        // no monitor terminal event.
        string executor = Src("src/OMNIX.Core/Tools/ToolExecutor.cs");
        Check(executor.Contains(
                "final self-verification failed: "),
            "bughunt-db1207: final verify exception journals partial");
    }
}
