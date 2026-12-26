using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Afghan skill pack tests (part J): domain templates, intent lexicon and
// weak-model simulation. Called once from Program.Main with its Check/Eq.
internal static class AfghanTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static DatabaseSpec Load(string name, JObject parameters = null)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name, parameters ?? new JObject(), out errors);
        Check(spec != null, "afghan template loads: " + name, string.Join("; ", errors));
        return spec;
    }

    private static double Eval(DatabaseSpec spec, string entityKey, string fieldKey, int row)
    {
        var entity = spec.Entity(entityKey);
        double value;
        bool ok = DatabaseCompiler.TryEvaluateFormula(
            spec, entity, entity.Field(fieldKey), entity.Rows[row], out value);
        Check(ok, "afghan eval " + entityKey + "." + fieldKey + "[" + row + "]");
        return value;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        TemplateGoldens();
        LexiconTests();
        WeakModelTests();
        AuditFixTests();
        TemplateParameterTests();
        SkillPackTests();
    }

    private static void TemplateGoldens()
    {
        // --- تانگ تیل ---
        var fuel = Load("fuel_station", new JObject { ["organization"] = "نمونه" });
        _eq("دیتابیس تانگ تیل نمونه", fuel.Title, "afghan fuel title");
        Check(fuel.Entities.Select(e => e.Sheet).SequenceEqual(new[]
            { "تانک‌ها", "پمپ‌ها", "فروش روزانه", "مشتریان", "فروش قرضی",
              "تأمین‌کنندگان", "خرید تیل", "مصارف" }), "afghan fuel sheets");
        Check(fuel.Entity("tanks").Field("fuel_type").Choices
            .SequenceEqual(new[] { "پترول", "دیزل", "گاز مایع", "روغنیات" }),
            "afghan fuel types پترول/دیزل/گاز");
        _eq("موجودی دفتری (لیتر/کیلو)", fuel.Entity("tanks").Field("book_stock").Label,
            "afghan fuel stock heading has unit");
        _eq(5630.0, Eval(fuel, "tanks", "book_stock", 0), "afghan fuel book stock opening+received-sold"); // 1000 + 5000 خرید - 370 فروش (db0137 derived)
        _eq(-50.0, Eval(fuel, "tanks", "variance", 0), "afghan fuel tank variance dip-book");
        Check(fuel.Summary.Metrics.Any(m => m.Aggregate == "sumif" && m.Criteria == "پترول"),
            "afghan fuel summary sumif پترول");
        _eq(24500.0, Eval(fuel, "daily_sales", "total", 0), "afghan fuel daily total");
        _eq("{total}-{cash}", fuel.Entity("daily_sales").Field("credit").Formula, "afghan fuel daily قرضی formula"); // 24500-20000
        _eq(370.0, Eval(fuel, "pumps", "meter_sold", 0), "afghan fuel meter sold");
        _eq("{total}-{paid}", fuel.Entity("credit_sales").Field("balance").Formula, "afghan fuel قرض باقی‌مانده formula");
        _eq(310000.0, Eval(fuel, "purchases", "total", 0), "afghan fuel purchase total");
        Check(fuel.Summary.Metrics.Count == 14, "afghan fuel summary metrics");

        // --- طلا فروشی: عیار is a choice, never a formula input ---
        var gold = Load("gold_shop");
        Check(gold.Entities.Select(e => e.Sheet).SequenceEqual(new[]
            { "اجناس طلا", "مشتریان", "فروش", "خرید طلا", "سفارش‌ها", "مصارف" }),
            "afghan gold sheets");
        _eq("choice", gold.Entity("items").Field("purity").Type, "afghan gold عیار is choice");
        Check(gold.Entity("items").Field("purity").Choices
            .Contains("۲۱ عیار (کویتی/عربی)"), "afghan gold Kuwaiti 21k choice");
        Check(gold.Entities.SelectMany(e => e.Fields)
            .Where(f => f.Type == "formula")
            .All(f => f.Formula == null || !f.Formula.Contains("purity")), "afghan gold no double purity"); // aggregate sale_count has no formula text (db0137)
        _eq(5.0, Eval(gold, "items", "net_weight", 0), "afghan gold وزن خالص after سنگ");
        _eq(20000.0, Eval(gold, "sales", "gold_price", 0), "afghan gold price = weight x rate once");
        _eq("{gold_price}+{making_total}", gold.Entity("sales").Field("total").Formula, "afghan gold total + اجرت ساخت formula"); // 20000+1500
        _eq("{net_weight}*{making_per_gram}", gold.Entity("sales").Field("making_total").Formula,
            "afghan gold اجرت derived, not typed");
        _eq(1500.0, Eval(gold, "sales", "making_total", 0), "afghan gold اجرت 5g x 300");
        _eq(21500.0, Eval(gold, "sales", "total", 0), "afghan gold chained total eval");
        _eq(1500.0, Eval(gold, "sales", "balance", 0), "afghan gold chained balance eval");
        Check(gold.Summary.Metrics.Any(m => m.Aggregate == "countif" && m.Criteria == "موجود"),
            "afghan gold summary countif موجود");
        _eq("{total}-{paid}", gold.Entity("sales").Field("balance").Formula, "afghan gold balance formula");
        _eq(26000.0, Eval(gold, "orders", "approx_total", 0), "afghan gold order total");
        _eq("{approx_total}-{advance}", gold.Entity("orders").Field("balance").Formula, "afghan gold order پیش‌پرداخت balance formula"); // 26000-10000
        Check(gold.Entity("customers").Field("tazkira") != null, "afghan gold تذکره field");

        // --- خوراکه فروشی ---
        var grocery = Load("grocery");
        Check(grocery.Entities.Select(e => e.Sheet).SequenceEqual(new[]
            { "تأمین‌کنندگان", "اجناس", "مشتریان", "فروش", "خرید اجناس", "مصارف" }),
            "afghan grocery sheets");
        Check(grocery.Entity("goods").Field("unit").Choices
            .SequenceEqual(new[] { "کیلو", "سیر", "چارک", "پاو", "کارتن", "دانه", "لیتر", "بسته", "بوجی" }),
            "afghan grocery units کیلو/سیر/کارتن");
        _eq("jalali-date", grocery.Entity("goods").Field("expiry").Type,
            "afghan grocery تاریخ انقضا jalali");
        _eq("sell_price", grocery.Entity("sales").Field("unit_price").SnapshotFromValueField,
            "afghan grocery نرخ ثابت هر فروش snapshot");
        _eq(28000.0, Eval(grocery, "purchases", "total", 0), "afghan grocery purchase total");
        _eq("{total}-{paid}", grocery.Entity("purchases").Field("balance").Formula, "afghan grocery supplier balance formula"); // 28000-20000

        // --- دواخانه ---
        var pharmacy = Load("pharmacy");
        Check(pharmacy.Title.Contains("دواخانه"), "afghan pharmacy title دواخانه");
        Check(pharmacy.Entity("medicines").Field("med_type").Choices.Contains("پیچکاری"),
            "afghan pharmacy پیچکاری choice");
        _eq("date", pharmacy.Entity("medicines").Field("expiry").Type,
            "afghan pharmacy printed expiry is Gregorian-labelled");
        Check(pharmacy.Entity("medicines").Field("expiry").Label.Contains("میلادی"),
            "afghan pharmacy expiry label says میلادی");
        _eq(3000.0, Eval(pharmacy, "purchases", "total", 0), "afghan pharmacy purchase total");

        // --- موبایل فروشی ---
        var mobile = Load("mobile_shop");
        Check(mobile.Entity("phones").Field("imei").Required, "afghan mobile IMEI required");
        _eq(1500.0, Eval(mobile, "repairs", "balance", 0), "afghan mobile repair balance");
        _eq("{price}-{discount}", mobile.Entity("sales").Field("total").Formula,
            "afghan mobile sale total formula");
        Check(mobile.Entity("sales").Field("balance").Label.Contains("قسط"),
            "afghan mobile قسط heading");

        // --- رستورانت ---
        var restaurant = Load("restaurant");
        Check(restaurant.Title.Contains("رستورانت"), "afghan restaurant title رستورانت");
        Check(restaurant.Entity("menu").Field("price").Label.Contains("فی پرس"),
            "afghan restaurant فی پرس heading");
        _eq(7000.0, Eval(restaurant, "purchases", "total", 0), "afghan restaurant purchase total");
        _eq(9000.0, Eval(restaurant, "purchases", "total", 1), "afghan restaurant purchase total 2");

        // --- every new template compiles to a complete golden plan ---
        foreach (string name in new[] { "fuel_station", "gold_shop", "grocery",
                     "pharmacy", "mobile_shop", "restaurant" })
        {
            var spec = Load(name);
            var plan = DatabaseCompiler.Compile(spec);
            Check(spec.Entities.All(e => plan.Sheets.Contains(e.Sheet)) &&
                  plan.Sheets.Contains("گزارش"),
                "afghan plan sheets: " + name, string.Join(",", plan.Sheets));
            Check(spec.Entities.All(e => plan.Stages.Any(s => s.Id == "db-create-" + e.Key)) &&
                  plan.Stages.Any(s => s.Id == "db-summary"),
                "afghan plan stages: " + name);
            // Sample rows are clearly examples; no invented real prices.
            Check(spec.Entities.SelectMany(e => e.Rows)
                    .All(r => r.ToString().Contains("نمونه")),
                "afghan sample rows labelled نمونه: " + name);
            // قرض/باقی‌مانده tracking exists in every domain.
            Check(spec.Entities.SelectMany(e => e.Fields)
                    .Any(f => f.Label.Contains("باقی‌مانده") || f.Label.Contains("قرض")),
                "afghan قرض tracking: " + name);
        }
    }

    private static void LexiconTests()
    {
        Check(AfghanIntent.AliasCount >= 120, "afghan lexicon size",
            AfghanIntent.AliasCount.ToString());
        // Every alias deterministically detects its own domain.
        foreach (string alias in AfghanIntent.AllAliases)
        {
            var detected = AfghanIntent.Detect(alias);
            _eq(AfghanIntent.TemplateForAlias(alias), detected.Template,
                "afghan alias detects: " + alias);
            Check(detected.IsKnownDomain, "afghan alias known domain: " + alias);
        }
        // Sentences a user actually types (Dari, transliteration, English).
        var cases = new Dictionary<string, string>
        {
            { "برای تانگ تیلم یک دیتابیس بساز", "fuel_station" },
            { "tang tel database please", "fuel_station" },
            { "fuel station records", "fuel_station" },
            { "دکان طلا فروشی دارم", "gold_shop" },
            { "tala foroshi system", "gold_shop" },
            { "خوراکه فروشی و دکان", "grocery" },
            { "khoraka shop database", "grocery" },
            { "دواخانه ما", "pharmacy" },
            { "dawakhana records", "pharmacy" },
            { "موبایل فروشی و ترمیم موبایل", "mobile_shop" },
            { "رستورانت ما در کابل", "restaurant" },
            { "هوتل و رستورانت", "restaurant" },
            { "دیتابیس مکتب", "school" },
            { "حاضری و معاش کارمندان", "attendance_payroll" },
            // Wrong-but-common user terms still resolve to the right domain;
            // generated output then uses the correct Dari term.
            { "بنزین فروشی بساز", "fuel_station" },
            { "داروخانه", "pharmacy" },
            { "رستوران", "restaurant" },
        };
        foreach (var pair in cases)
            _eq(pair.Value, AfghanIntent.Detect(pair.Key).Template,
                "afghan intent sentence: " + pair.Key);
        _eq(null, AfghanIntent.Detect("hello there").Template,
            "afghan intent unrelated is null");
        var clothing = AfghanIntent.Detect("لباس فروشی");
        Check(clothing.Template == null && clothing.FallbackTemplate == "shop" &&
              clothing.DomainFa == "لباس فروشی", "afghan intent clothing fallback");
        var workshop = AfghanIntent.Detect("ورکشاپ ترمیم موتر");
        Check(workshop.Template == null && workshop.IsKnownDomain,
            "afghan intent workshop known, no template");

        // Template-name resolution for weak models.
        _eq("fuel_station", AfghanIntent.ResolveTemplateName("تانگ تیل"), "afghan resolve تانگ تیل");
        _eq("fuel_station", AfghanIntent.ResolveTemplateName("tang_tel"), "afghan resolve tang_tel");
        _eq("gold_shop", AfghanIntent.ResolveTemplateName("gold shop"), "afghan resolve gold shop");
        _eq("grocery", AfghanIntent.ResolveTemplateName("خوراکه"), "afghan resolve خوراکه");
        _eq(null, AfghanIntent.ResolveTemplateName("hospital"), "afghan resolve hospital ambiguous");
        _eq(null, AfghanIntent.ResolveTemplateName("nonsense"), "afghan resolve nonsense null");

        // Intent cross-check: wrong-but-valid template is rejected with
        // both names; correct, fallback and undetected requests pass.
        string mismatch = AfghanIntent.TemplateMismatch(
            "برای تانگ تیلم یک دیتابیس بساز", "shop");
        Check(mismatch != null && mismatch.Contains("fuel_station") &&
              mismatch.Contains("shop"), "afghan intent mismatch fuel vs shop",
            mismatch ?? "null");
        Check(AfghanIntent.TemplateMismatch(
            "برای تانگ تیلم یک دیتابیس بساز", "fuel_station") == null,
            "afghan intent match passes");
        Check(AfghanIntent.TemplateMismatch("لباس فروشی بساز", "shop") == null,
            "afghan intent fallback passes");
        Check(AfghanIntent.TemplateMismatch("لباس فروشی بساز", "school") != null,
            "afghan intent fallback mismatch blocked");
        Check(AfghanIntent.TemplateMismatch("یک دیتابیس بساز", "school") == null,
            "afghan intent undetected never blocks");
        Check(AfghanIntent.TemplateMismatch("", "shop") == null,
            "afghan intent empty request never blocks");

        // Load accepts aliases; unknown known-domain gets a precise hint.
        Check(Load("تانگ تیل").Title.Contains("تانگ تیل"), "afghan load by Dari name");
        Check(Load("tang_tel") != null, "afghan load by transliteration");
        List<string> errors;
        Check(DatabaseTemplates.Load("لباس فروشی", new JObject(), out errors) == null &&
              errors.Any(e => e.Contains("لباس فروشی") && e.Contains("shop")),
            "afghan load known-domain hint", string.Join("; ", errors));
        Check(DatabaseTemplates.Load("nonsense", new JObject(), out errors) == null &&
              errors.Any(e => e.Contains("fuel_station") && e.Contains("gold_shop")),
            "afghan load unknown lists new templates", string.Join("; ", errors));
    }

    private static List<string> SpecErrors(string json)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec == null, "afghan weak spec rejected, never a broken plan");
        return errors;
    }

    private static void WeakModelTests()
    {
        // Forbidden term in title -> repair hint naming the correct term.
        var errors = SpecErrors(
            "{\"title\":\"دیتابیس بنزین فروشی\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"مقدار (لیتر)\",\"type\":\"number\"}]}]}");
        Check(errors.Any(e => e.Contains("تانگ تیل")), "afghan weak بنزین فروشی hint",
            string.Join("; ", errors));

        // Double purity multiplication -> precise gold repair hint.
        errors = SpecErrors(
            "{\"title\":\"طلا فروشی\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"weight\",\"label\":\"وزن (گرام)\",\"type\":\"number\"}," +
            "{\"key\":\"rate\",\"label\":\"نرخ فی گرام (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"purity\",\"label\":\"عیار\",\"type\":\"number\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{weight}*{rate}*{purity}\"}]}]}");
        Check(errors.Any(e => e.Contains("purity") && e.Contains("عیار")),
            "afghan weak double purity hint", string.Join("; ", errors));

        // Gregorian date in a Persian spec -> Jalali hint; میلادی label exempt.
        errors = SpecErrors(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"date\",\"label\":\"تاریخ\",\"type\":\"date\"}]}]}");
        Check(errors.Any(e => e.Contains("jalali-date")), "afghan weak Gregorian hint",
            string.Join("; ", errors));
        List<string> okErrors;
        var ok = DatabaseSpecParser.Parse(
            "{\"title\":\"دواخانه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"meds\",\"sheet\":\"دواها\",\"title\":\"دواها\",\"fields\":[" +
            "{\"key\":\"expiry\",\"label\":\"تاریخ انقضا (میلادی روی بسته)\",\"type\":\"date\"}]}]}",
            out okErrors);
        Check(ok != null, "afghan printed میلادی expiry allowed", string.Join("; ", okErrors));

        // Malformed / partial specs: precise errors, null spec, no plan.
        Check(SpecErrors("not json").Any(e => e.Contains("not valid JSON")),
            "afghan weak malformed JSON hint");
        Check(SpecErrors("{\"title\":\"دکان\"}").Any(e => e.Contains("entities")),
            "afghan weak missing entities hint");
        Check(SpecErrors(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}]," +
            "\"rows\":[{\"qty\":\"پنج\",\"bogus\":1}]}]}")
            .Any(e => e.Contains("unknown field key")),
            "afghan weak unknown row field hint");

        // Forbidden-term matching is word-boundary aware.
        string replacement;
        _eq(null, AfghanIntent.ForbiddenTermIn("دیتابیس رستورانت", out replacement),
            "afghan رستورانت not flagged");
        _eq("بنزین فروشی", AfghanIntent.ForbiddenTermIn("بنزین‌فروشی", out replacement),
            "afghan بنزین‌فروشی flagged");
        _eq("تانگ تیل", replacement, "afghan forbidden replacement");

        // Template fallback: a vague weak-model request still builds clean.
        var detected = AfghanIntent.Detect("یک سیستم برای تیل فروشی می‌خواهم");
        var spec = Load(detected.Template);
        Check(DatabaseCompiler.Compile(spec).Stages.Count > 20,
            "afghan weak request -> template fallback plan");
    }

    // Traceability-audit fixes: each check names a gap that shipped before.
    private static void AuditFixTests()
    {
        // Formula cycle a={b}, b={a} must be a repair hint, not circular refs.
        var errors = SpecErrors(
            "{\"title\":\"x\",\"language\":\"en\",\"entities\":[{\"key\":\"a\",\"sheet\":\"S\",\"title\":\"S\",\"fields\":[" +
            "{\"key\":\"x\",\"label\":\"X\",\"type\":\"formula\",\"formula\":\"{y}+1\"}," +
            "{\"key\":\"y\",\"label\":\"Y\",\"type\":\"formula\",\"formula\":\"{x}+1\"}]}]}");
        Check(errors.Any(e => e.Contains("cycle")), "audit formula cycle rejected",
            string.Join("; ", errors));

        // Bad Afghan phone in sample rows rejected; +93 form accepted.
        errors = SpecErrors(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{\"key\":\"c\",\"sheet\":\"مشتریان\",\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"phone\",\"label\":\"شماره تماس\",\"type\":\"phone\"}],\"rows\":[{\"phone\":\"12345\"}]}]}");
        Check(errors.Any(e => e.Contains("Afghan mobile")), "audit bad phone rejected",
            string.Join("; ", errors));
        List<string> okErrors;
        Check(DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{\"key\":\"c\",\"sheet\":\"مشتریان\",\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"phone\",\"label\":\"شماره تماس\",\"type\":\"phone\"}],\"rows\":[{\"phone\":\"+93 700 123 456\"}]}]}",
            out okErrors) != null, "audit +93 phone accepted", string.Join("; ", okErrors));

        // English spec gets English province names, Persian gets Persian.
        var en = DatabaseSpecParser.Parse(
            "{\"title\":\"Shop\",\"language\":\"en\",\"entities\":[{\"key\":\"c\",\"sheet\":\"Customers\",\"title\":\"Customers\",\"fields\":[" +
            "{\"key\":\"province\",\"label\":\"Province\",\"type\":\"choice\",\"choices\":\"provinces\"}]}]}",
            out okErrors);
        Check(en != null && en.Entity("c").Field("province").Choices.Contains("Kabul") &&
              en.Entity("c").Field("province").Choices.Count == 34,
            "audit en provinces are English", string.Join("; ", okErrors));

        // Forbidden term inside a choice / summary label is a repair hint.
        errors = SpecErrors(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{\"key\":\"s\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"kind\",\"label\":\"نوع\",\"type\":\"choice\",\"choices\":[\"بنزین فروشی\",\"سایر\"]}]}]}");
        Check(errors.Any(e => e.Contains("تانگ تیل")), "audit forbidden choice rejected",
            string.Join("; ", errors));
        errors = SpecErrors(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{\"key\":\"s\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}]}]," +
            "\"summary\":{\"metrics\":[{\"label\":\"مجموع داروخانه\",\"entity\":\"s\",\"aggregate\":\"count\"}]}}");
        Check(errors.Any(e => e.Contains("دواخانه")), "audit forbidden summary label rejected",
            string.Join("; ", errors));

        // Duplicate / blank choices rejected.
        errors = SpecErrors(
            "{\"title\":\"x\",\"language\":\"en\",\"entities\":[{\"key\":\"s\",\"sheet\":\"S\",\"title\":\"S\",\"fields\":[" +
            "{\"key\":\"k\",\"label\":\"K\",\"type\":\"choice\",\"choices\":[\"A\",\"A\"]}]}]}");
        Check(errors.Any(e => e.Contains("duplicate choice")), "audit duplicate choice rejected",
            string.Join("; ", errors));

        // Choice containing a comma routes to the reference-lists sheet
        // instead of splitting in the inline validation source.
        var comma = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"en\",\"entities\":[{\"key\":\"s\",\"sheet\":\"S\",\"title\":\"S\",\"fields\":[" +
            "{\"key\":\"k\",\"label\":\"K\",\"type\":\"choice\",\"choices\":[\"Kabul, Herat\",\"Other\"]}]}]}",
            out okErrors);
        Check(comma != null, "audit comma choice parses", string.Join("; ", okErrors));
        if (comma != null)
        {
            var plan = DatabaseCompiler.Compile(comma);
            Check(plan.Sheets.Contains("Lists"), "audit comma choice uses lists sheet");
            var validate = plan.Stages.FirstOrDefault(s => s.Id == "db-validate-s-k");
            Check(validate != null &&
                  validate.Args.ToString().Contains("Lists"),
                "audit comma choice validation points at lists");
        }

        // Bounded spec retries enforced in code.
        var budget = new SpecRetryBudget();
        Check(budget.TryConsume() && budget.TryConsume() && budget.TryConsume() &&
              !budget.TryConsume() && budget.Exhausted && budget.Remaining == 0,
            "audit spec retry budget caps at 3");
        budget.Reset();
        Check(!budget.Exhausted && budget.Remaining == SpecRetryBudget.MaxAttempts,
            "audit spec retry budget resets per request");
        Check(budget.ExhaustedText().Contains("do not call build_database again"),
            "audit exhausted text tells model to stop");

        // Formula-column formats follow the heading unit.
        var fa = new DatabaseSpec { Language = "fa" };
        _eq(DesignSystem.PercentFormat, DesignSystem.NumberFormatFor(fa,
            new DbField { Key = "pct", Label = "فیصدی حاضری", Type = "formula" }),
            "audit percent formula format");
        _eq(DesignSystem.DecimalFormat, DesignSystem.NumberFormatFor(fa,
            new DbField { Key = "net_weight", Label = "وزن خالص (گرام)", Type = "formula" }),
            "audit gram formula format keeps decimals");
        _eq(DesignSystem.MoneyFormatFa, DesignSystem.NumberFormatFor(fa,
            new DbField { Key = "balance", Label = "باقی‌مانده (افغانی)", Type = "formula" }),
            "audit AFN formula format");

        // Every shipped template must fit the compiled-plan stage bound
        // ExecutionPlan.SubmitCompiled enforces (was 80: fuel/gold/grocery/
        // pharmacy/mobile compiled to 83-113 and could never run).
        foreach (string name in DatabaseTemplates.Names)
        {
            var plan = DatabaseCompiler.Compile(Load(name));
            Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
                "audit template within stage bound: " + name,
                plan.Stages.Count + " stages");
            Check(plan.Stages.All(s => s.Checks.Count >= 1 && s.Checks.Count <= 12),
                "audit template postconditions per stage: " + name);
        }

        // School/attendance templates ship COUNTIF حاضر/غایب + guarded average.
        foreach (string name in new[] { "school", "attendance_payroll" })
        {
            var spec = Load(name);
            Check(spec.Summary.Metrics.Any(m => m.Aggregate == "countif" && m.Criteria == "حاضر") &&
                  spec.Summary.Metrics.Any(m => m.Aggregate == "countif" && m.Criteria == "غایب") &&
                  spec.Summary.Metrics.Any(m => m.Aggregate == "average"),
                "audit " + name + " countif/average summary metrics");
            string summaryArgs = DatabaseCompiler.Compile(spec).Stages
                .First(s => s.Id == "db-summary").Args.ToString();
            Check(summaryArgs.Contains("COUNTIF(") && summaryArgs.Contains("AVERAGE("),
                "audit " + name + " compiled COUNTIF/AVERAGE");
        }
    }

    // Template parameter validation/escaping + intent particle audit:
    // weak-model parameter wobble must be a repair error or a correct
    // build, never a throw or the wrong template.
    private static void TemplateParameterTests()
    {
        List<string> errors;
        // Non-string language used to throw ArgumentException out of
        // Load (object/array) instead of returning a repair error.
        foreach (string json in new[]
                 { "{\"language\":{\"x\":1}}", "{\"language\":[\"fa\"]}",
                   "{\"language\":5}", "{\"language\":true}" })
        {
            var bad = DatabaseTemplates.Load("shop", JObject.Parse(json), out errors);
            Check(bad == null && errors.Count > 0,
                "afghan template non-string language is an error: " + json,
                string.Join("; ", errors));
        }
        // fa spellings the custom-spec parser accepts are Dari here too.
        foreach (string lang in new[]
                 { "fa", "FA", " fa ", "fa-IR", "fa_AF", "Persian", "Dari",
                   "دری", "فارسی" })
        {
            var spec = DatabaseTemplates.Load("shop",
                new JObject { ["language"] = lang }, out errors);
            Check(spec != null, "afghan template language accepted: " + lang,
                string.Join("; ", errors));
        }
        var en = DatabaseTemplates.Load("shop",
            new JObject { ["language"] = "en" }, out errors);
        Check(en == null && errors.Any(e => e.Contains("Dari (fa)")),
            "afghan template language en still precise error",
            string.Join("; ", errors));

        // A supplied title carrying {organization} is substituted like
        // the template's own title (it used to stay literal).
        var titled = DatabaseTemplates.Load("shop", new JObject
        {
            ["organization"] = "نور",
            ["title"] = "دیتابیس {organization}"
        }, out errors);
        Check(titled != null && titled.Title == "دیتابیس نور",
            "afghan template title placeholder substituted",
            titled == null ? string.Join("; ", errors) : titled.Title);

        // Canonical template name with hyphen/space/punctuation wobble
        // resolves to itself: "gov payroll" used to fall into Detect
        // and return attendance_payroll via the payroll alias.
        _eq("gov_payroll", AfghanIntent.ResolveTemplateName("gov-payroll"),
            "afghan resolve gov-payroll");
        _eq("gov_payroll", AfghanIntent.ResolveTemplateName("gov payroll"),
            "afghan resolve gov payroll");
        _eq("attendance_payroll",
            AfghanIntent.ResolveTemplateName("attendance-payroll"),
            "afghan resolve attendance-payroll");
        _eq("shop", AfghanIntent.ResolveTemplateName("shop."),
            "afghan resolve shop. punctuation");
        _eq(null, AfghanIntent.ResolveTemplateName("gold"),
            "afghan resolve gold still ambiguous");

        // Bare معاش is the payroll domain noun ("معاش بساز"), like
        // طلا/خوراکه for their domains; معاش دولتی stays gov.
        _eq("attendance_payroll", AfghanIntent.Detect("معاش بساز").Template,
            "afghan detect bare معاش");
        _eq("gov_payroll", AfghanIntent.Detect("معاش دولتی بساز").Template,
            "afghan detect معاش دولتی stays gov");
        _eq("attendance_payroll", AfghanIntent.ResolveTemplateName("معاش"),
            "afghan resolve معاش");

        // Madda-less spellings (اموزشگاه/ارایشگاه/ارشیف) match the
        // lexicon aliases آموزشگاه/آرایشگاه/آرشیف.
        _eq("کورس آموزشی", AfghanIntent.Detect("اموزشگاه زبان").DomainFa,
            "afghan detect اموزشگاه");
        _eq("سلمانی", AfghanIntent.Detect("ارایشگاه").DomainFa,
            "afghan detect ارایشگاه");
        _eq("دوسیه و آرشیف", AfghanIntent.Detect("ارشیف اسناد").DomainFa,
            "afghan detect ارشیف");

        // Forbidden terms with attached plural/possessive suffixes are
        // still forbidden; رستورانت (correct) stays unflagged.
        string replacement;
        _eq("خودرو", AfghanIntent.ForbiddenTermIn("خودروها", out replacement),
            "afghan forbidden خودروها");
        _eq("تلفن همراه",
            AfghanIntent.ForbiddenTermIn("تلفن همراهم", out replacement),
            "afghan forbidden تلفن همراهم");
        _eq("بنزین", AfghanIntent.ForbiddenTermIn("بنزینی", out replacement),
            "afghan forbidden بنزینی");
        _eq(null, AfghanIntent.ForbiddenTermIn("رستورانت", out replacement),
            "afghan forbidden رستورانت clean");
        _eq(null, AfghanIntent.ForbiddenTermIn("دیتابیس دکان", out replacement),
            "afghan forbidden clean دکان");
    }

    private static void SkillPackTests()
    {
        string text;
        using (var stream = typeof(AfghanTests).Assembly
                   .GetManifestResourceStream("OMNIX.Skills.afghan-business.md"))
        {
            Check(stream != null, "afghan skill pack embedded");
            if (stream == null) return;
            using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
        }
        foreach (string must in new[]
                 { "تانگ تیل", "بنزین فروشی", "طلا فروشی", "خوراکه فروشی",
                   "دواخانه", "fuel_station", "gold_shop", "grocery",
                   "اجرت ساخت", "باقی‌مانده", "پیش‌پرداخت", "1403/07/15" })
            Check(text.Contains(must), "afghan skill mentions: " + must);
        string prompt = DatabaseTemplates.PromptSection();
        Check(prompt.Contains("تانگ تیل") && prompt.Contains("fuel_station") &&
              prompt.Contains("NEVER بنزین فروشی"), "afghan prompt section terms");
    }
}
