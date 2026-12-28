using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Afghan government offices (دفاتر دولتی) + Dari lexicon + detail
// dead-ends: duplicate names, partial payments, returns/cancel, Jalali
// leap/rollover, negative stock, mixed currency, audit/soft-delete.
internal static class GovLexiconTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool c, string name, string detail = null)
    {
        _check(c, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        GovTemplateTests();
        GovPrimitiveTests();
        LexiconTests();
        DetailTests();
    }

    private static DatabaseSpec LoadTemplate(string name)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name,
            new JObject { ["organization"] = "ریاست نمونه" }, out errors);
        Check(spec != null, "gov: template loads " + name,
            string.Join("; ", errors));
        return spec;
    }

    private static double Eval(DatabaseSpec spec, string entityKey,
                               string fieldKey)
    {
        var entity = spec.Entity(entityKey);
        double value = double.NaN;
        bool ok = entity != null && entity.Rows.Count > 0 &&
            DatabaseCompiler.TryEvaluateFormula(spec, entity,
                entity.Field(fieldKey), entity.Rows[0], out value);
        Check(ok, "gov: formula evaluates " + entityKey + "." + fieldKey);
        return ok ? value : double.NaN;
    }

    private static void GovTemplateTests()
    {
        // حاضری و معاش دولتی
        var payroll = LoadTemplate("gov_payroll");
        if (payroll != null)
        {
            Check(payroll.Entities.Any(e => e.Primitive == "gov_employee") &&
                  payroll.Entities.Any(e => e.Primitive == "gov_payroll") &&
                  payroll.Entities.Any(e => e.Primitive == "leave") &&
                  payroll.Entities.Any(e => e.Primitive == "attendance"),
                "gov: payroll template composes employee/attendance/leave/payroll");
            // قابل تادیه = (20000+3000+0) - 500 - 1000 - 1600 = 19900
            Eq(23000.0, Eval(payroll, "gov_payroll", "gross"),
                "gov: مجموع استحقاق reconciles");
            Eq(19900.0, Eval(payroll, "gov_payroll", "net"),
                "gov: قابل تادیه reconciles");
            Eq(15.0, Eval(payroll, "leave", "remaining"),
                "gov: مانده رخصتی reconciles (20-5)");
            var plan = DatabaseCompiler.Compile(payroll);
            Check(plan != null && plan.Stages.Count > 0,
                "gov: payroll template compiles");
        }

        // وارده و صادره
        var corr = LoadTemplate("correspondence");
        if (corr != null)
        {
            var entity = corr.Entity("correspondence");
            Check(entity != null &&
                  entity.Fields.Any(f => f.Label.Contains("وارده") ||
                                         f.Key == "direction") &&
                  entity.Fields.Any(f => f.Label == "اجراات") &&
                  entity.Fields.Any(f => f.Label == "ثبت‌کننده"),
                "gov: correspondence has اجراات + audit ثبت‌کننده");
            Check(corr.Entities.Any(e => e.Primitive == "archive_file"),
                "gov: correspondence composes archive_file");
        }

        // تحویلخانه
        var wh = LoadTemplate("warehouse");
        if (wh != null)
        {
            Eq(65.0, Eval(wh, "warehouse_issue", "remaining"),
                "gov: موجودی reconciles (100-35)");
            // Per-row received value (qty_in*price), NOT cumulative
            // remaining*price repeated on every movement row.
            Eq(25000.0, Eval(wh, "warehouse_issue", "total_value"),
                "gov: قیمت ورودی reconciles (100*250)");
        }

        // Aliases resolve deterministically.
        Eq("gov_payroll", AfghanIntent.Detect("دیتابیس معاش دولتی شعبه ما").Template,
            "gov: alias معاش دولتی/شعبه");
        Eq("gov_payroll", AfghanIntent.Detect("لیست بست و قدم کارمندان وزارت").Template,
            "gov: alias بست/قدم/وزارت");
        Eq("correspondence", AfghanIntent.Detect("دفتر وارده و صادره مکتوب‌ها").Template,
            "gov: alias وارده/صادره");
        Eq("warehouse", AfghanIntent.Detect("دیتابیس تحویلخانه اجناس").Template,
            "gov: alias تحویلخانه");
        Eq("gov_payroll", AfghanIntent.ResolveTemplateName("حاضری و معاش دولتی"),
            "gov: template name resolves from Dari");
        Check(!CompositionPrimitives.IsNovelDomain("دیتابیس معاش دولتی بساز"),
            "gov: known gov domain stays template, not novel");
    }

    private static void GovPrimitiveTests()
    {
        string[] govIds = { "gov_employee", "gov_payroll", "leave",
            "correspondence", "archive_file", "budget_allotment",
            "procurement", "warehouse_issue", "travel_expense" };
        foreach (string id in govIds)
            Check(CompositionPrimitives.ById(id) != null,
                "gov: primitive exists " + id);

        // Compose a whole ministry office from digits.
        var json = CompositionPrimitives.ComposeSpecJson(
            "دفتر ریاست نمونه", "fa",
            new[] { "gov_employee", "correspondence", "archive_file",
                    "budget_allotment", "procurement", "warehouse_issue",
                    "travel_expense", "summary_metrics" });
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json.ToString(), out errors);
        Check(spec != null, "gov: ministry composition parses",
            string.Join("; ", errors));
        if (spec == null) return;
        Eq(180000.0, Eval(spec, "budget_allotment", "remaining"),
            "gov: مانده تخصیص reconciles (500000-320000)");
        Check(Math.Abs(Eval(spec, "budget_allotment", "spent_percent") - 0.64) < 0.001,
            "gov: فیصدی مصرف reconciles");
        Eq(1000.0, Eval(spec, "travel_expense", "balance"),
            "gov: مانده سفر reconciles (15000-14000)");
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan != null && plan.Stages.Count > 0,
            "gov: ministry composition compiles");

        // Select pulls gov digits for a gov request.
        var selected = CompositionPrimitives.Select(
            "برای شعبه ما وارده و صادره و تحویلخانه و تدارکات بساز");
        Check(selected.Any(p => p.Id == "correspondence") &&
              selected.Any(p => p.Id == "warehouse_issue") &&
              selected.Any(p => p.Id == "procurement"),
            "gov: Select finds correspondence/warehouse/procurement");

        // No invented rates: payroll forbidden text says so, بست is the
        // documented 1-8 structure only.
        var bast = CompositionPrimitives.ById("gov_employee")
            .Fields.First(f => f.Key == "bast");
        Eq(8, bast.ChoicesFa.Length, "gov: بست ۱-۸ documented structure");
        Check(CompositionPrimitives.ById("gov_payroll").Forbidden
                .Contains("never invent"),
            "gov: payroll never invents rates");
    }

    private static void LexiconTests()
    {
        Check(DariLexicon.Entries.Length >= 60,
            "lexicon: 60+ canonical headings",
            DariLexicon.Entries.Length.ToString());
        Eq("تانگ تیل", DariLexicon.NormalizeHeading("بنزین فروشی"),
            "lexicon: بنزین فروشی -> تانگ تیل");
        Eq("دواخانه", DariLexicon.NormalizeHeading("داروخانه"),
            "lexicon: داروخانه -> دواخانه");
        Eq("مکتب", DariLexicon.NormalizeHeading("مدرسه"),
            "lexicon: مدرسه -> مکتب");
        Eq("شفاخانه", DariLexicon.NormalizeHeading("بیمارستان"),
            "lexicon: بیمارستان -> شفاخانه");
        Eq("موتر", DariLexicon.NormalizeHeading("خودرو"),
            "lexicon: خودرو -> موتر");
        Eq("تذکره", DariLexicon.NormalizeHeading("شناسنامه"),
            "lexicon: شناسنامه -> تذکره");
        Eq("رخصتی", DariLexicon.NormalizeHeading("مرخصی"),
            "lexicon: مرخصی -> رخصتی");
        Eq("معاش", DariLexicon.NormalizeHeading("حقوق"),
            "lexicon: حقوق -> معاش");
        Eq("باقی", DariLexicon.NormalizeHeading("baqi"),
            "lexicon: transliteration baqi -> باقی");
        Eq("صنف", DariLexicon.NormalizeHeading("کلاس"),
            "lexicon: کلاس -> صنف");
        Eq("گدام", DariLexicon.NormalizeHeading("انبار"),
            "lexicon: انبار -> گدام");
        Eq("بل", DariLexicon.NormalizeHeading("فاکتور"),
            "lexicon: فاکتور -> بل");
        Eq("پطرول", DariLexicon.NormalizeHeading("بنزین"),
            "lexicon: بنزین -> پطرول");
        Eq("تخلص", DariLexicon.NormalizeHeading("نام خانوادگی"),
            "lexicon: نام خانوادگی -> تخلص");
        Eq(null, DariLexicon.NormalizeHeading("xyzzy"),
            "lexicon: unknown stays unknown");

        // Validator rejects forbidden substitutes in generated headings.
        string replacement;
        Eq("بیمارستان", AfghanIntent.ForbiddenTermIn("دیتابیس بیمارستان", out replacement),
            "lexicon: validator flags بیمارستان");
        Eq("شفاخانه", replacement, "lexicon: replacement شفاخانه");
        Eq("مغازه", AfghanIntent.ForbiddenTermIn("مغازه نمونه", out replacement),
            "lexicon: validator flags مغازه");
        Eq(null, AfghanIntent.ForbiddenTermIn("دیتابیس شفاخانه و دکان", out replacement),
            "lexicon: correct Afghan terms pass");

        // Every primitive Dari heading is free of forbidden terms.
        foreach (var p in CompositionPrimitives.All)
        {
            string bad = AfghanIntent.ForbiddenTermIn(
                p.TitleFa + " " + p.SheetFa + " " +
                string.Join(" ", p.Fields.Select(f => f.LabelFa).ToArray()),
                out replacement);
            Check(bad == null, "lexicon: primitive headings clean " + p.Id, bad);
        }
    }

    private static void DetailTests()
    {
        // Duplicate names: ولد + تذکره disambiguation fields exist.
        var customer = CompositionPrimitives.ById("customer");
        Check(customer.Fields.Any(f => f.Key == "father") &&
              customer.Fields.Any(f => f.Key == "tazkira"),
            "detail: customer ولد/تذکره disambiguation");

        // Partial payments: balance formula + نیمه‌پرداخت status.
        var payment = CompositionPrimitives.ById("payment");
        Check(payment.Fields.Any(f => f.Key == "balance" && f.Type == "formula") &&
              payment.Fields.First(f => f.Key == "status").ChoicesFa
                  .Contains("نیمه‌پرداخت"),
            "detail: partial payment باقی‌مانده + نیمه‌پرداخت");

        // Mixed currency: افغانی/دالر choice, never summed together.
        var currency = payment.Fields.First(f => f.Key == "currency");
        Check(currency.ChoicesFa.Contains("افغانی") &&
              currency.ChoicesFa.Contains("دالر") &&
              payment.Forbidden.Contains("never sum"),
            "detail: mixed AFN/USD separated");

        // Returns/cancellations are statuses, rows never erased.
        var saleStatus = CompositionPrimitives.ById("sale")
            .Fields.First(f => f.Key == "status");
        Check(saleStatus.ChoicesFa.Contains("برگشتی") &&
              saleStatus.ChoicesFa.Contains("لغو"),
            "detail: sale برگشتی/لغو status");

        // Soft-delete + audit columns.
        var doc = CompositionPrimitives.ById("document");
        Check(doc.Fields.First(f => f.Key == "status").ChoicesFa
                .Contains("حذف‌شده") &&
              doc.Fields.Any(f => f.Key == "registered_by") &&
              doc.Fields.Any(f => f.Key == "registered_date"),
            "detail: document soft-delete + audit columns");
        var archive = CompositionPrimitives.ById("archive_file");
        Check(archive.Fields.First(f => f.Key == "status").ChoicesFa
                .Contains("حذف‌شده"),
            "detail: archive soft-delete");

        // Negative stock stays visible (no MAX hiding).
        var invRemaining = CompositionPrimitives.ById("inventory")
            .Fields.First(f => f.Key == "remaining");
        Check(invRemaining.Formula == "{stock_in}-{stock_out}",
            "detail: negative stock visible, not MAX-hidden");
        var whRemaining = CompositionPrimitives.ById("warehouse_issue")
            .Fields.First(f => f.Key == "remaining");
        Check(whRemaining.AggregateTerms != null &&
              whRemaining.AggregateTerms.Length == 2 &&
              whRemaining.AggregateTerms[0].Sign == 1 &&
              whRemaining.AggregateTerms[1].Sign == -1,
            "detail: warehouse موجودی cumulative in-out, can expose negative");

        // Jalali leap year + month lengths + year rollover.
        Check(JalaliCalendar.IsValid(1403, 12, 30),
            "detail: 1403 leap — حوت 30 valid");
        Check(!JalaliCalendar.IsValid(1404, 12, 30),
            "detail: 1404 not leap — حوت 30 invalid");
        Check(JalaliCalendar.IsValid(1403, 6, 31) &&
              !JalaliCalendar.IsValid(1403, 7, 31),
            "detail: month lengths سنبله 31 / میزان 30");
        Eq(12, JalaliCalendar.MonthNamesFa.Length,
            "detail: 12 Jalali months حمل..حوت");
        Eq("حوت", JalaliCalendar.MonthNamesFa[11],
            "detail: year ends حوت, rolls to حمل");

        // Same-day multiple entries: registers key on نمبر id, not date.
        var corr = CompositionPrimitives.ById("correspondence");
        Check(corr.Fields.Any(f => f.Key == "id" && f.Type == "id") &&
              corr.Fields.Any(f => f.Key == "date"),
            "detail: same-day entries distinguished by نمبر");

        // Price change mid-period: نرخ snapshot per sale row.
        Check(CompositionPrimitives.ById("sale").Forbidden
                .Contains("snapshot"),
            "detail: نرخ snapshot survives price changes");

        // Sign-off blocks: امضا fields on payroll/warehouse.
        Check(CompositionPrimitives.ById("gov_payroll").Fields
                .Any(f => f.LabelFa == "امضا") &&
              CompositionPrimitives.ById("warehouse_issue").Fields
                .Any(f => f.LabelFa.Contains("امضا")),
            "detail: امضا sign-off columns");
    }
}
