using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Database/Excel/Word/PPT bug-hunt regressions (base 395fc47, cycle
// 2026-12-24 02:37 Kabul): two petrol tanks each took the full station
// stock, pump meter ignored credit sales, pharmacy batches shared one
// stock, qualified لغو/برگشتی choices entered totals, approval-pending
// counted as money, یورو/درهم summed with افغانی, cumulative registers
// (leave/warehouse) rejected duplicate keys, verification warnings
// vanished into a "completed" monitor event, applied-but-unverified
// stages reported as never created, verify-throw labelled apply_failed.
internal static class BughuntDb0237Tests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(BughuntDb0237Tests).Assembly
                   .GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null) throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
    }

    private static DatabaseSpec Load(string name)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name, new JObject(), out errors, TemplateReader);
        Check(spec != null, "bughunt-db0237: template loads " + name,
            string.Join("; ", errors));
        return spec;
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static double Eval(DatabaseSpec spec, string entityKey,
        string fieldKey, int row)
    {
        var entity = spec.Entity(entityKey);
        double value;
        bool ok = DatabaseCompiler.TryEvaluateFormula(
            spec, entity, entity.Field(fieldKey), entity.Rows[row], out value);
        Check(ok, "bughunt-db0237: eval " + entityKey + "." + fieldKey + "[" + row + "]");
        return ok ? value : double.NaN;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        FuelPerTank();
        PharmacyBatch();
        ExcludedVariants();
        ApprovalPending();
        CurrencyVariants();
        DuplicateComposite();
        StageMonitorCounts();
        HunterFindings();
    }

    // ---- 1. fuel stock is per tank, meter counts credit sales ----
    private static void FuelPerTank()
    {
        var fuel = Load("fuel_station");
        if (fuel == null) return;
        var tanks = fuel.Entity("tanks");
        Check(tanks.Field("received").AggregateSelfMatchField == "name" &&
              tanks.Field("sold").AggregateSelfMatchField == "name" &&
              tanks.Field("received").AggregateTerms.All(t => t.MatchField == "tank") &&
              tanks.Field("sold").AggregateTerms.All(t => t.MatchField == "tank"),
            "bughunt-db0237: tank stock matches tank name, not fuel_type");
        foreach (string key in new[] { "daily_sales", "credit_sales", "purchases" })
            Check(fuel.Entity(key).Field("tank") != null,
                "bughunt-db0237: " + key + " names its tank");
        Check(fuel.Entity("credit_sales").Field("pump") != null,
            "bughunt-db0237: credit sale names its pump");
        // Samples still reconcile exactly.
        Check(Math.Abs(Eval(fuel, "tanks", "book_stock", 0) - 5630) < 0.001 &&
              Math.Abs(Eval(fuel, "tanks", "book_stock", 1) - 7670) < 0.001,
            "bughunt-db0237: tank samples reconcile per tank");
        Check(Math.Abs(Eval(fuel, "pumps", "sales_qty", 0) - 370) < 0.001 &&
              Math.Abs(Eval(fuel, "pumps", "meter_variance", 0)) < 0.001 &&
              Math.Abs(Eval(fuel, "pumps", "sales_qty", 1) - 330) < 0.001 &&
              Math.Abs(Eval(fuel, "pumps", "meter_variance", 1)) < 0.001,
            "bughunt-db0237: pump meter = daily + credit sales");
    }

    // ---- 2. pharmacy stock is per batch ----
    private static void PharmacyBatch()
    {
        var pharm = Load("pharmacy");
        if (pharm == null) return;
        var stock = pharm.Entity("medicines").Field("stock");
        Check(stock.AggregateTerms.All(t =>
                t.Also2MatchField == "batch" && t.Also2SelfField == "batch"),
            "bughunt-db0237: medicine stock matches batch");
        Check(pharm.Entity("sales").Field("batch") != null &&
              pharm.Entity("purchases").Field("batch") != null,
            "bughunt-db0237: pharmacy sale/purchase name the batch");
        Check(Math.Abs(Eval(pharm, "medicines", "stock", 0) - 200) < 0.001 &&
              Math.Abs(Eval(pharm, "medicines", "stock", 2) - 49) < 0.001,
            "bughunt-db0237: pharmacy samples reconcile per batch");
    }

    // ---- 3. qualified cancelled/returned choices leave totals ----
    private static void ExcludedVariants()
    {
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"لغو‌شده توسط مشتری\",\"برگشتی از مشتری\",\"مسترد\",\"ردیف\"]}]," +
            "\"rows\":[{\"total\":100,\"status\":\"تکمیل\"}," +
            "{\"total\":50,\"status\":\"لغو‌شده توسط مشتری\"}," +
            "{\"total\":30,\"status\":\"برگشتی از مشتری\"}," +
            "{\"total\":20,\"status\":\"مسترد\"}]}]}",
            "bughunt-db0237: qualified-status spec parses");
        if (spec == null) return;
        var excluded = AccountingSemantics.ExcludedValuesFor(
            spec.Entity("sales").Field("status"));
        Check(excluded.Contains("لغو‌شده توسط مشتری") &&
              excluded.Contains("برگشتی از مشتری") &&
              excluded.Contains("مسترد") &&
              !excluded.Contains("ردیف") &&
              !excluded.Contains("تکمیل"),
            "bughunt-db0237: qualified لغو/برگشتی excluded, ردیف not رد",
            string.Join(",", excluded));
        Check(AccountingSemantics.IsExcludedRow(spec.Entity("sales"),
                  spec.Entity("sales").Rows[1]) &&
              !AccountingSemantics.IsExcludedRow(spec.Entity("sales"),
                  spec.Entity("sales").Rows[0]),
            "bughunt-db0237: excluded-row check follows qualified status");
    }

    // ---- 4. approval pending is not yet money ----
    private static void ApprovalPending()
    {
        var spec = Parse(
            "{\"title\":\"دفتر\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"approvals\",\"sheet\":\"تأییدها\",\"title\":\"تأییدها\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"در انتظار\",\"تأیید\",\"رد\"]}],\"rows\":[]}," +
            "{\"key\":\"orders\",\"sheet\":\"سفارش‌ها\",\"title\":\"سفارش‌ها\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"در انتظار\",\"در جریان\",\"تکمیل\",\"لغو\"]}],\"rows\":[]}]}",
            "bughunt-db0237: approval/order spec parses");
        if (spec == null) return;
        var approval = AccountingSemantics.ExcludedValuesFor(
            spec.Entity("approvals").Field("status"));
        var order = AccountingSemantics.ExcludedValuesFor(
            spec.Entity("orders").Field("status"));
        Check(approval.Contains("در انتظار") && approval.Contains("رد"),
            "bughunt-db0237: approval در انتظار + رد excluded from totals",
            string.Join(",", approval));
        Check(!order.Contains("در انتظار") && order.Contains("لغو"),
            "bughunt-db0237: plain order در انتظار still counts",
            string.Join(",", order));
    }

    // ---- 5. یورو/درهم are currencies, never summed with افغانی ----
    private static void CurrencyVariants()
    {
        var spec = Parse(
            "{\"title\":\"صرافی\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"payments\",\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی/یورو)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"یورو\"]}],\"rows\":[]}]}",
            "bughunt-db0237: euro spec parses");
        if (spec != null)
            Check(AccountingSemantics.CurrencyField(spec.Entity("payments")) != null,
                "bughunt-db0237: افغانی/یورو is a currency dimension");
        Check(AccountingSemantics.IsCurrencyChoice("درهم امارات") &&
              AccountingSemantics.IsCurrencyChoice("€") &&
              !AccountingSemantics.IsCurrencyChoice("نقد"),
            "bughunt-db0237: درهم/€ currency choices recognised");
    }

    // ---- 6. composite keys + cumulative registers ----
    private static void DuplicateComposite()
    {
        // Two leave rows for one employee (cumulative register) parse.
        var leave = Parse(
            "{\"title\":\"دفتر\",\"language\":\"fa\",\"compose\":[\"gov_employee\",\"leave\"]}",
            "bughunt-db0237: gov leave compose parses");
        Check(leave != null && leave.Entity("leave") != null,
            "bughunt-db0237: leave entity composed");
        // Cumulative register: two movement rows, same employee key.
        var register = Parse(
            "{\"title\":\"رخصتی\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"leave\",\"sheet\":\"رخصتی‌ها\",\"title\":\"رخصتی‌ها\",\"fields\":[" +
            "{\"key\":\"employee\",\"label\":\"اسم کارمند\",\"type\":\"text\"}," +
            "{\"key\":\"days\",\"label\":\"تعداد روز\",\"type\":\"number\"}," +
            "{\"key\":\"entitlement\",\"label\":\"استحقاق (روز)\",\"type\":\"number\"}," +
            "{\"key\":\"remaining\",\"label\":\"مانده رخصتی (روز)\",\"type\":\"formula\"," +
            "\"aggregate\":{\"baseField\":\"entitlement\",\"selfMatchField\":\"employee\",\"terms\":[" +
            "{\"entity\":\"leave\",\"matchField\":\"employee\",\"valueField\":\"days\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"employee\":\"احمد (نمونه)\",\"days\":5,\"entitlement\":20}," +
            "{\"employee\":\"احمد (نمونه)\",\"days\":3,\"entitlement\":20}]}]}",
            "bughunt-db0237: duplicate leave rows same employee parse");
        if (register != null)
            Check(Math.Abs(Eval(register, "leave", "remaining", 1) - 12) < 0.001,
                "bughunt-db0237: leave remaining cumulative 20-5-3");
        // Same goods name in two units: stock key is name+unit.
        var goods = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"سیر\",\"کیلو\"]}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"total\":true," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1," +
            "\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\"," +
            "\"excludeField\":\"status\",\"excludeValues\":[\"لغو\",\"برگشتی\"]}]}}]," +
            "\"rows\":[{\"name\":\"برنج (نمونه)\",\"unit\":\"سیر\",\"opening_stock\":10}," +
            "{\"name\":\"برنج (نمونه)\",\"unit\":\"کیلو\",\"opening_stock\":70}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"سیر\",\"کیلو\"]}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"لغو\",\"برگشتی\"]}]," +
            "\"rows\":[{\"good\":\"برنج (نمونه)\",\"qty\":1,\"unit\":\"سیر\",\"status\":\"تکمیل\"}]}]}",
            "bughunt-db0237: same name two units parses (composite key)");
        if (goods != null)
            Check(Math.Abs(Eval(goods, "goods", "stock", 0) - 9) < 0.001 &&
                  Math.Abs(Eval(goods, "goods", "stock", 1) - 70) < 0.001,
                "bughunt-db0237: سیر sale never deducts کیلو stock");
        // Exact composite duplicate still rejected.
        List<string> errors;
        var dup = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"سیر\",\"کیلو\"]}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"total\":true," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1," +
            "\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\"}]}}]," +
            "\"rows\":[{\"name\":\"برنج\",\"unit\":\"سیر\",\"opening_stock\":1}," +
            "{\"name\":\"برنج\",\"unit\":\"سیر\",\"opening_stock\":2}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"سیر\",\"کیلو\"]}],\"rows\":[]}]}",
            out errors);
        Check(dup == null && errors.Any(e => e.Contains("duplicate sample")),
            "bughunt-db0237: exact name+unit duplicate still rejected",
            string.Join("; ", errors));
    }

    // ---- 7. stage monitor counts: warnings, applied, duration ----
    private static CompiledStage Stage(string id)
    {
        return new CompiledStage
        {
            Id = id, Tool = "format_range", Description = id,
            Args = new JObject()
        };
    }

    private static void StageMonitorCounts()
    {
        // Verification warning: recorded with its stage id, not success.
        var ends = new List<string>();
        var warned = new StageRunner
        {
            Apply = stage => { },
            Verify = stage => Task.FromResult("POSTCONDITIONS FAILED: x"),
            OnStageEnd = (stage, ms, outcome) =>
                ends.Add(stage.Id + ":" + outcome + ":" + (ms >= 0))
        }.RunAsync(new List<CompiledStage> { Stage("create-items") })
            .GetAwaiter().GetResult();
        Check(!warned.Success && warned.Warnings.Count == 1 &&
              warned.WarningStageIds.Count == 1 &&
              warned.WarningStageIds[0] == "create-items" &&
              warned.Applied == 1 && warned.Verified == 0,
            "bughunt-db0237: warning carries stage id, never success");
        Check(ends.Count == 1 && ends[0] == "create-items:warning:True",
            "bughunt-db0237: stage-end particle with outcome+duration",
            string.Join(",", ends));
        // Verify throws after apply: VerificationFailed, Applied=1.
        var boom = new StageRunner
        {
            Apply = stage => { },
            Verify = stage => { throw new InvalidOperationException("read-back"); }
        }.RunAsync(new List<CompiledStage> { Stage("s1") })
            .GetAwaiter().GetResult();
        Check(boom.Outcome == StageRunOutcome.VerificationFailed &&
              boom.Applied == 1 && boom.Completed == 0,
            "bughunt-db0237: verify-throw is verification_failed, applied counted");
        // Verified stage end outcome.
        ends.Clear();
        var ok = new StageRunner
        {
            Apply = stage => { },
            Verify = stage => Task.FromResult("POSTCONDITIONS PASSED"),
            OnStageEnd = (stage, ms, outcome) => ends.Add(outcome)
        }.RunAsync(new List<CompiledStage> { Stage("s2") })
            .GetAwaiter().GetResult();
        Check(ok.Success && ok.Verified == 1 && ends.Count == 1 &&
              ends[0] == "verified",
            "bughunt-db0237: verified stage-end outcome recorded");
    }

    // ---- 8. parallel-hunter findings ----
    private static void HunterFindings()
    {
        // Omitted type inferred from payload.
        var inferred = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"choices\":[\"تکمیل\",\"لغو\"]}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"double_amount\",\"label\":\"دوبرابر (افغانی)\",\"formula\":\"{amount}*2\"}]," +
            "\"rows\":[{\"status\":\"لغو\",\"amount\":100}]}]}",
            "bughunt-db0237: typeless choice/formula spec parses");
        if (inferred != null)
        {
            var sales = inferred.Entity("sales");
            Check(sales.Field("status").Type == "choice" &&
                  sales.Field("double_amount").Type == "formula" &&
                  AccountingSemantics.IsExcludedRow(sales, sales.Rows[0]),
                "bughunt-db0237: typeless status is choice, لغو excluded");
        }
        // ارز label is a currency dimension.
        var arz = Parse(
            "{\"title\":\"صرافی\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"money_type\",\"label\":\"ارز\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}],\"rows\":[]}]}",
            "bughunt-db0237: ارز spec parses");
        if (arz != null)
            Check(AccountingSemantics.CurrencyField(arz.Entity("sales")) != null,
                "bughunt-db0237: ارز splits افغانی/دالر totals");
        // Cross-entity aggregate cycle rejected.
        List<string> errors;
        var cycle = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"a\",\"sheet\":\"الف\",\"title\":\"الف\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":" +
            "{\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"b\",\"matchField\":\"name\"," +
            "\"valueField\":\"stock\",\"sign\":1}]}}],\"rows\":[{\"name\":\"جنس\"}]}," +
            "{\"key\":\"b\",\"sheet\":\"ب\",\"title\":\"ب\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":" +
            "{\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"a\",\"matchField\":\"name\"," +
            "\"valueField\":\"stock\",\"sign\":1}]}}],\"rows\":[{\"name\":\"جنس\"}]}]}",
            out errors);
        Check(cycle == null && errors.Any(e => e.Contains("cycle")),
            "bughunt-db0237: cross-entity aggregate cycle rejected",
            string.Join("; ", errors));
        // Snapshot from mixed-currency catalogue rejected.
        var snap = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"products\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"جنس\",\"currency\":\"دالر\",\"sell_price\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"products\",\"field\":\"name\"}}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت (افغانی)\",\"type\":\"money\"," +
            "\"snapshotFrom\":{\"entity\":\"products\",\"matchField\":\"name\"," +
            "\"valueField\":\"sell_price\"}}],\"rows\":[{\"item\":\"جنس\"}]}]}",
            out errors);
        Check(snap == null && errors.Any(e => e.Contains("catalogue")),
            "bughunt-db0237: mixed-currency catalogue snapshot rejected",
            string.Join("; ", errors));
        // Journal: style-blind guard, marker substring, PPT slide id.
        var before = new List<JournalCellSnapshot> { new JournalCellSnapshot {
            Row = 1, Col = 1, Kind = "text", Value = "x", FillColorOle = "" } };
        var after = new List<JournalCellSnapshot> { new JournalCellSnapshot {
            Row = 1, Col = 1, Kind = "text", Value = "x", FillColorOle = "255" } };
        var liveRestyled = new List<JournalCellSnapshot> { new JournalCellSnapshot {
            Row = 1, Col = 1, Kind = "text", Value = "x", FillColorOle = "65280" } };
        Check(!JournalSnapshot.ExcelRangeGuardAllows(before, after, liveRestyled) &&
              JournalSnapshot.ExcelRangeGuardAllows(before, after, after),
            "bughunt-db0237: Excel guard compares style, not only value");
        Check(!JournalSnapshot.MarkerRefersToSheet("='Data2'!$A$1", "Data") &&
              JournalSnapshot.MarkerRefersToSheet("='Data'!$A$1", "Data") &&
              JournalSnapshot.MarkerRefersToSheet("='O''Brien'!$A$1", "O'Brien") &&
              !JournalSnapshot.MarkerRefersToSheet("=#REF!$A$1", "Data"),
            "bughunt-db0237: sheet marker matches exact sheet only");
        var created = new JournalEntry { Snapshot = new JournalSnapshot {
            Kind = JournalRevertKind.PowerPointCreatedShape, ShapeId = 5 } };
        Check(!created.Reversible,
            "bughunt-db0237: created shape without SlideId not reversible");
        created.Snapshot.SlideId = 42;
        created.DocumentKey = JournalEntry.DocumentKeyFor(
            @"C:\Docs\Deck.pptx"); // db2207 guard, db0937b
        created.Snapshot.PptCreatedContentHash = "abc"; // db0507
        Check(created.Reversible,
            "bughunt-db0237: created shape with SlideId reversible");
    }
}
