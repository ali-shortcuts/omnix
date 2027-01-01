using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Synthetic corpus + formula-precision tests (part L).
//
// HONEST SCOPE: this does not fine-tune any model and these are not real
// Afghan business records. It is a deterministic generator (fixed LCG seed)
// producing 1,000+ varied *valid* specs/requests across every template in
// the tree plus custom Dari/English specs, then running the real validator
// (DatabaseSpecParser / DatabaseTemplates.Load), the real compiler
// (DatabaseCompiler.Compile) and an independent formula checker over every
// generated formula. Totals are recomputed here from the raw sample values
// with a separate evaluator (not DatabaseCompiler.TryEvaluateFormula) and
// reconciled against both the compiler's evaluator and the summary metrics.
// Patterns are grounded in docs/AFGHAN-EXAMPLES.md.
internal static class CorpusTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static readonly List<string> Failures = new List<string>();
    private static int _cases;
    private static int _formulasChecked;
    private static int _valuesReconciled;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Fail(string where, string what)
    {
        if (Failures.Count < 40) Failures.Add(where + ": " + what);
    }

    // Deterministic LCG (Numerical Recipes constants): same corpus on every
    // runtime/OS, unlike seeded System.Random whose algorithm is an
    // implementation detail.
    private sealed class Rng
    {
        private uint _state;
        public Rng(uint seed) { _state = seed == 0 ? 1 : seed; }
        public uint Next()
        {
            _state = _state * 1664525u + 1013904223u;
            return _state >> 8;
        }
        public int Int(int minInclusive, int maxExclusive)
        {
            return minInclusive + (int)(Next() % (uint)(maxExclusive - minInclusive));
        }
        public bool Bool(int percentTrue) { return Int(0, 100) < percentTrue; }
        public T Pick<T>(params T[] items) { return items[Int(0, items.Length)]; }
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        var watch = Stopwatch.StartNew();
        CatalogueGoldens();
        TemplateCorpus();
        CustomCorpus();
        RequestCorpus();
        GapTests();
        watch.Stop();
        Console.WriteLine("corpus: " + _cases + " cases, " + _formulasChecked +
            " formulas checked, " + _valuesReconciled + " values reconciled, " +
            Failures.Count + " failures, " + watch.ElapsedMilliseconds + " ms");
        Check(_cases >= 1000, "corpus: at least 1000 cases", _cases + " cases");
        Check(Failures.Count == 0, "corpus: all cases pass",
            string.Join(" | ", Failures.Take(8)));
    }

    // ---------- formula catalogue goldens (exact strings) ----------

    private static void CatalogueGoldens()
    {
        _eq("=IF(COUNT($D5,$E5)<2,\"\",IFERROR($D5*$E5,\"\"))",
            FormulaCatalogue.LineTotal("$D5", "$E5"), "catalogue: line total qty*price");
        _eq("=IF(COUNT($F5,$G5)<2,\"\",IFERROR($F5-$G5,\"\"))",
            FormulaCatalogue.Balance("$F5", "$G5"), "catalogue: balance total-paid");
        _eq("=IF(COUNT($C5,$D5,$E5)<3,\"\",IFERROR($C5+$D5-$E5,\"\"))",
            FormulaCatalogue.StockOnHand("$C5", "$D5", "$E5"), "catalogue: stock opening+in-out");
        _eq("=IF(COUNT($G5,$F5)<2,\"\",IFERROR($G5-$F5,\"\"))",
            FormulaCatalogue.FuelLitresSold("$G5", "$F5"), "catalogue: fuel meter end-start");
        _eq("=IF(COUNT($F5,$H5,$I5)<3,\"\",IFERROR($F5*$H5+$I5,\"\"))",
            FormulaCatalogue.GoldTotal("$F5", "$H5", "$I5"),
            "catalogue: gold net*rate+اجرت (no purity factor)");
        _eq("=IF(COUNT($E5,$F5,$G5)<3,\"\",IFERROR($E5+$F5-$G5,\"\"))",
            FormulaCatalogue.PayrollNet("$E5", "$F5", "$G5"), "catalogue: payroll net");
        _eq("=IF(COUNT($P5,$T5)<2,\"\",IF($T5=0,\"\",$P5/$T5))",
            FormulaCatalogue.AttendancePercent("$P5", "$T5"),
            "catalogue: attendance % zero-guarded");
        _eq("=IF(COUNT('فروش'!$F$5:$F$204)=0,\"\",AVERAGE('فروش'!$F$5:$F$204))",
            FormulaCatalogue.AverageGuarded("فروش", "F", 5, 204),
            "catalogue: guarded average");
        _eq("=IF(COUNT($H5,$F5)<2,\"\",IFERROR(MAX(0,$H5-$F5),\"\"))",
            FormulaCatalogue.ReorderQty("$H5", "$F5"), "catalogue: reorder qty floored");

        // Every catalogue pattern: Office-2013 functions only, invariants hold,
        // and no pattern ever multiplies by purity/karat.
        var patterns = FormulaCatalogue.Patterns();
        Check(patterns.Count >= 15, "catalogue: pattern count", patterns.Count.ToString());
        foreach (var p in patterns)
        {
            string problem = FormulaProblem(p.ExcelExample, 500);
            Check(problem == null, "catalogue invariant: " + p.NameEn,
                problem + " :: " + p.ExcelExample);
            Check(!Regex.IsMatch(p.ExcelExample + " " + (p.SpecFormula ?? ""),
                    @"(?i)purity|karat|ayar"),
                "catalogue: no purity factor in " + p.NameEn);
        }
        // Bad cell refs fail closed instead of emitting a broken formula.
        bool threw = false;
        try { FormulaCatalogue.LineTotal("D5;DROP", "$E5"); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "catalogue: invalid cell ref rejected");
    }

    // ---------- corpus: template parameter variants ----------

    private static void TemplateCorpus()
    {
        string[] orgs = { null, "احمد", "Ahmad Trading" };
        int[] capacities = { 20, 50, 200, 500 };
        foreach (string name in DatabaseTemplates.Names)
        foreach (string org in orgs)
        foreach (int capacity in capacities)
        foreach (bool sample in new[] { true, false })
        {
            _cases++;
            string where = "template " + name + " org=" + (org ?? "-") +
                           " cap=" + capacity + " sample=" + sample;
            var parameters = new JObject { ["capacity"] = capacity, ["sampleData"] = sample };
            if (org != null) parameters["organization"] = org;
            List<string> errors;
            var spec = DatabaseTemplates.Load(name, parameters, out errors);
            if (spec == null) { Fail(where, "load: " + string.Join("; ", errors)); continue; }
            VerifySpec(where, spec);
        }
    }

    // ---------- corpus: generated custom specs ----------

    private static readonly string[] JalaliDates =
        { "1403/01/01", "1403/07/15", "1403/12/30", "1404/06/31", "1402/12/29", "1405/03/10" };
    private static readonly string[] Phones =
        { "0700 123 456", "+93 799 123 456", "0788123456", "۰۷۰۰۱۲۳۴۵۶" };
    private static readonly string[] NamesFa =
        { "احمد (نمونه)", "فاطمه (نمونه)", "علی (نمونه)", "مریم (نمونه)", "یوسف (نمونه)" };

    private static double Amount(Rng rng, int variant, double scale)
    {
        // Edge cases are injected deterministically, not left to chance.
        switch (variant % 23)
        {
            case 0: return 0;
            case 1: return 1;
            case 2: return 999999999;          // large AFN amount
            case 3: return 0.5;                // fractional qty/weight
            case 4: return 123456.75;
        }
        return Math.Round(rng.Int(0, 1000) * scale / 10.0, 2);
    }

    private static JObject Field(string key, string label, string type,
        bool total = false, string formula = null, string[] choices = null,
        string lookupEntity = null, string lookupField = null,
        string autoEntity = null, string autoMatch = null, string autoValue = null,
        bool snapshot = false)
    {
        var f = new JObject { ["key"] = key, ["label"] = label, ["type"] = type };
        if (total) f["total"] = true;
        if (formula != null) f["formula"] = formula;
        if (choices != null) f["choices"] = new JArray(choices);
        if (lookupEntity != null)
            f["lookup"] = new JObject { ["entity"] = lookupEntity, ["field"] = lookupField };
        if (autoEntity != null)
            f[snapshot ? "snapshotFrom" : "autoFrom"] = new JObject
            {
                ["entity"] = autoEntity, ["matchField"] = autoMatch, ["valueField"] = autoValue
            };
        return f;
    }

    private static JObject Entity(string key, string sheet, JArray fields, JArray rows)
    {
        return new JObject
        {
            ["key"] = key, ["sheet"] = sheet, ["title"] = sheet,
            ["fields"] = fields, ["rows"] = rows
        };
    }

    private static JObject Row(params object[] keyValues)
    {
        var row = new JObject();
        for (int i = 0; i + 1 < keyValues.Length; i += 2)
        {
            object v = keyValues[i + 1];
            if (v == null) continue; // missing optional field
            row[(string)keyValues[i]] = v is double d ? (JToken)d
                : v is int n ? (JToken)n : (JToken)v.ToString();
        }
        return row;
    }

    private static JObject Spec(string title, string language, int capacity,
        params JObject[] entities)
    {
        return new JObject
        {
            ["title"] = title, ["language"] = language, ["capacity"] = capacity,
            ["sampleData"] = true, ["entities"] = new JArray(entities)
        };
    }

    private static int RowCount(Rng rng, int variant)
    {
        if (variant % 17 == 0) return 0; // empty-rows edge case
        return rng.Int(1, 7);
    }

    private static JObject BuildCustom(int domain, Rng rng, int variant)
    {
        int capacity = rng.Pick(20, 100, 200, 300, 500);
        int rows = RowCount(rng, variant);
        var data = new JArray();
        switch (domain)
        {
            case 0: // تانگ تیل daily sales
                for (int i = 0; i < rows; i++)
                {
                    double qty = Amount(rng, variant + i, 100);
                    double rate = 40 + rng.Int(0, 60);
                    double cash = variant % 11 == 0 ? qty * rate + 5000 // overpay -> negative قرضی
                        : Math.Round(qty * rate * rng.Int(0, 101) / 100.0);
                    string fuel = rng.Pick("پترول", "دیزل", "گاز مایع");
                    data.Add(Row("date", rng.Pick(JalaliDates),
                        "fuel_type", fuel,
                        "qty", qty, "unit", fuel == "گاز مایع" ? "کیلو" : "لیتر",
                        "rate", rate, "cash", cash,
                        "seller", rng.Bool(70) ? NamesFa[i % NamesFa.Length] : null));
                }
                return Spec("دیتابیس تانگ تیل نمونه", "fa", capacity, Entity("daily_sales", "فروش روزانه",
                    new JArray(
                        Field("date", "تاریخ", "jalali-date"),
                        Field("fuel_type", "نوع تیل", "choice", choices: new[] { "پترول", "دیزل", "گاز مایع", "روغنیات" }),
                        Field("qty", "مقدار (لیتر/کیلو)", "number", total: true),
                        Field("unit", "واحد فروش", "choice", choices: new[] { "لیتر", "کیلو" }),
                        Field("rate", "نرخ فی لیتر (افغانی)", "money"),
                        Field("total", "مجموع فروش (افغانی)", "formula", total: true, formula: "{qty}*{rate}"),
                        Field("cash", "نقد دریافت‌شده (افغانی)", "money", total: true),
                        Field("credit", "قرضی (افغانی)", "formula", total: true, formula: "{total}-{cash}"),
                        Field("seller", "مسئول فروش", "text")), data));
            case 1: // طلا فروشی sale with derived اجرت
                for (int i = 0; i < rows; i++)
                {
                    double gross = Math.Round(Amount(rng, variant + i, 2) + 1, 2);
                    data.Add(Row("date", rng.Pick(JalaliDates),
                        "customer", NamesFa[i % NamesFa.Length],
                        "phone", rng.Bool(60) ? rng.Pick(Phones) : null,
                        "purity", rng.Pick("۲۴ عیار", "۲۱ عیار (کویتی/عربی)", "۱۸ عیار (ایرانی)"),
                        "gross_weight", gross,
                        "stone_weight", Math.Round(gross * rng.Int(0, 20) / 100.0, 2),
                        "rate_per_gram", 3000 + rng.Int(0, 3000),
                        "making_per_gram", rng.Int(0, 800),
                        "paid", Amount(rng, variant + i + 5, 5000)));
                }
                return Spec("دیتابیس طلا فروشی نمونه", "fa", capacity, Entity("sales", "فروش طلا",
                    new JArray(
                        Field("date", "تاریخ", "jalali-date"),
                        Field("customer", "نام مشتری", "text"),
                        Field("phone", "شماره تماس", "phone"),
                        Field("purity", "عیار", "choice", choices: new[] { "۲۴ عیار", "۲۱ عیار (کویتی/عربی)", "۱۸ عیار (ایرانی)" }),
                        Field("gross_weight", "وزن مجموع (گرام)", "number"),
                        Field("stone_weight", "وزن سنگ (گرام)", "number"),
                        Field("net_weight", "وزن خالص (گرام)", "formula", total: true, formula: "{gross_weight}-{stone_weight}"),
                        Field("rate_per_gram", "نرخ فی گرام (افغانی)", "money"),
                        Field("making_per_gram", "اجرت ساخت فی گرام (افغانی)", "money"),
                        Field("making_total", "اجرت ساخت مجموع (افغانی)", "formula", total: true, formula: "{net_weight}*{making_per_gram}"),
                        Field("gold_price", "قیمت طلا (افغانی)", "formula", total: true, formula: "{net_weight}*{rate_per_gram}"),
                        Field("total", "مجموع قابل پرداخت (افغانی)", "formula", total: true, formula: "{gold_price}+{making_total}"),
                        Field("paid", "پرداخت‌شده (افغانی)", "money", total: true),
                        Field("balance", "باقی‌مانده (افغانی)", "formula", total: true, formula: "{total}-{paid}")), data));
            case 2: // خوراکه فروشی goods + sales with lookup/snapshotFrom + countif/sumif
            {
                var goods = new JArray();
                string[] items = { "برنج (نمونه)", "روغن (نمونه)", "چای سبز (نمونه)", "شکر (نمونه)" };
                for (int i = 0; i < items.Length; i++)
                    goods.Add(Row("name", items[i],
                        "unit", rng.Pick("سیر", "چارک", "کیلو", "کارتن", "بوجی"),
                        "buy_price", 100 + rng.Int(0, 2000),
                        "sell_price", 150 + rng.Int(0, 2500),
                        "stock", Amount(rng, variant + i, 10)));
                for (int i = 0; i < rows; i++)
                    data.Add(Row("date", rng.Pick(JalaliDates),
                        "product", items[rng.Int(0, items.Length)],
                        "customer", NamesFa[i % NamesFa.Length],
                        "qty", Amount(rng, variant + i, 5),
                        "paid", Amount(rng, variant + i + 3, 1000),
                        "status", rng.Pick("نقد", "قرضی")));
                var spec = Spec("دیتابیس خوراکه فروشی نمونه", "fa", capacity,
                    Entity("goods", "اجناس", new JArray(
                        Field("name", "نام جنس", "text"),
                        Field("unit", "واحد", "choice", choices: new[] { "سیر", "چارک", "پاو", "کیلو", "گرام", "لیتر", "کارتن", "بوجی", "دانه" }),
                        Field("buy_price", "قیمت خرید فی واحد (افغانی)", "money"),
                        Field("sell_price", "قیمت فروش فی واحد (افغانی)", "money"),
                        Field("stock", "موجودی", "number", total: true)), goods),
                    Entity("sales", "فروش", new JArray(
                        Field("date", "تاریخ", "jalali-date"),
                        Field("product", "جنس", "lookup", lookupEntity: "goods", lookupField: "name"),
                        Field("customer", "مشتری", "text"),
                        Field("qty", "مقدار", "number", total: true),
                        Field("unit_price", "نرخ ثابت هر فروش فی واحد (افغانی)", "money",
                            autoEntity: "goods", autoMatch: "name", autoValue: "sell_price",
                            snapshot: true),
                        Field("total", "مجموع (افغانی)", "formula", total: true, formula: "{qty}*{unit_price}"),
                        Field("paid", "پرداخت‌شده (افغانی)", "money", total: true),
                        Field("balance", "باقی‌مانده (افغانی)", "formula", total: true, formula: "{total}-{paid}"),
                        Field("status", "وضعیت", "choice", choices: new[] { "نقد", "قرضی" })), data));
                spec["summary"] = new JObject
                {
                    ["sheet"] = "گزارش", ["title"] = "گزارش کلی",
                    ["metrics"] = new JArray(
                        new JObject { ["label"] = "تعداد فروش قرضی", ["entity"] = "sales", ["field"] = "status", ["aggregate"] = "countif", ["criteria"] = "قرضی" },
                        new JObject { ["label"] = "مبلغ فروش قرضی (افغانی)", ["entity"] = "sales", ["field"] = "status", ["sumField"] = "total", ["aggregate"] = "sumif", ["criteria"] = "قرضی" },
                        new JObject { ["label"] = "میانگین مجموع فروش (افغانی)", ["entity"] = "sales", ["field"] = "total", ["aggregate"] = "average" },
                        new JObject { ["label"] = "مجموع باقی‌مانده (افغانی)", ["entity"] = "sales", ["field"] = "balance", ["aggregate"] = "sum" })
                };
                return spec;
            }
            case 3: // دواخانه stock in-out + Gregorian expiry (labelled میلادی)
                for (int i = 0; i < rows; i++)
                    data.Add(Row("name", "دوا نمونه " + (i + 1),
                        "opening", Amount(rng, variant + i, 20),
                        "stock_in", Amount(rng, variant + i + 2, 20),
                        "stock_out", Amount(rng, variant + i + 4, 10),
                        "sell_price", 10 + rng.Int(0, 500),
                        "expiry", rng.Pick("2026-12-31", "2027-06-30", "2028-01-31")));
                return Spec("دیتابیس دواخانه نمونه", "fa", capacity, Entity("medicines", "دواها",
                    new JArray(
                        Field("name", "نام دوا", "text"),
                        Field("opening", "موجودی اول", "number"),
                        Field("stock_in", "ورودی", "number", total: true),
                        Field("stock_out", "خروجی", "number", total: true),
                        Field("on_hand", "موجودی فعلی", "formula", total: true, formula: "{opening}+{stock_in}-{stock_out}"),
                        Field("sell_price", "قیمت فروش (افغانی)", "money"),
                        Field("expiry", "تاریخ انقضا (میلادی روی بسته)", "date")), data));
            case 4: // مکتب fees
                for (int i = 0; i < rows; i++)
                    data.Add(Row("name", NamesFa[i % NamesFa.Length],
                        "province", rng.Pick("کابل", "هرات", "بلخ", "قندهار"),
                        "phone", rng.Bool(70) ? rng.Pick(Phones) : null,
                        "fee", Amount(rng, variant + i, 2000),
                        "paid", Amount(rng, variant + i + 7, 2000),
                        "birth", rng.Pick(JalaliDates)));
                return Spec("دیتابیس مکتب نمونه", "fa", capacity, Entity("students", "شاگردان",
                    new JArray(
                        Field("name", "نام شاگرد", "text"),
                        Field("province", "ولایت", "choice", choices: new[] { "کابل", "هرات", "بلخ", "قندهار" }),
                        Field("phone", "شماره تماس", "phone"),
                        Field("fee", "فیس (افغانی)", "money", total: true),
                        Field("paid", "پرداخت‌شده (افغانی)", "money", total: true),
                        Field("balance", "باقی‌مانده (افغانی)", "formula", total: true, formula: "{fee}-{paid}"),
                        Field("birth", "تاریخ تولد", "jalali-date")), data));
            case 5: // معاشات payroll
                for (int i = 0; i < rows; i++)
                    data.Add(Row("employee", NamesFa[i % NamesFa.Length],
                        "month", rng.Pick("حمل", "ثور", "جوزا", "میزان", "حوت"),
                        "base", Amount(rng, variant + i, 3000),
                        "overtime", Amount(rng, variant + i + 2, 500),
                        "deduction", Amount(rng, variant + i + 4, 300),
                        "paid", Amount(rng, variant + i + 6, 3000)));
                return Spec("دیتابیس معاشات نمونه", "fa", capacity, Entity("payroll", "معاش ماهانه",
                    new JArray(
                        Field("employee", "نام کارمند", "text"),
                        Field("month", "ماه", "choice", choices: new[] { "حمل", "ثور", "جوزا", "سرطان", "اسد", "سنبله", "میزان", "عقرب", "قوس", "جدی", "دلو", "حوت" }),
                        Field("base", "معاش اساسی (افغانی)", "money", total: true),
                        Field("overtime", "اضافه‌کاری (افغانی)", "money", total: true),
                        Field("deduction", "کسرات (افغانی)", "money", total: true),
                        Field("net", "معاش خالص (افغانی)", "formula", total: true, formula: "{base}+{overtime}-{deduction}"),
                        Field("paid", "پرداخت‌شده (افغانی)", "money", total: true),
                        Field("balance", "باقی‌مانده (افغانی)", "formula", total: true, formula: "{net}-{paid}")), data));
            case 6: // حاضری attendance percent (total_days > 0; zero case is a documented gap)
                for (int i = 0; i < rows; i++)
                {
                    int totalDays = rng.Pick(22, 26, 30, 31);
                    data.Add(Row("employee", NamesFa[i % NamesFa.Length],
                        "present_days", rng.Int(0, totalDays + 1),
                        "total_days", totalDays));
                }
                return Spec("دیتابیس حاضری نمونه", "fa", capacity, Entity("attendance", "حاضری ماهانه",
                    new JArray(
                        Field("employee", "نام کارمند", "text"),
                        Field("present_days", "روزهای حاضر", "number", total: true),
                        Field("total_days", "روزهای کاری ماه", "number"),
                        Field("absent_days", "روزهای غایب", "formula", total: true, formula: "{total_days}-{present_days}"),
                        Field("attendance_pct", "فیصدی حاضری", "formula", formula: "{present_days}/{total_days}")), data));
            case 7: // fuel meter + tank variance chain
                for (int i = 0; i < rows; i++)
                {
                    double start = rng.Int(0, 900000);
                    data.Add(Row("pump", "پمپ نمونه " + (i + 1),
                        "meter_start", start,
                        "meter_current", start + Amount(rng, variant + i, 100),
                        "opening", Amount(rng, variant + i + 2, 1000),
                        "received", Amount(rng, variant + i + 4, 1000),
                        "dip", Amount(rng, variant + i + 6, 1000)));
                }
                return Spec("دیتابیس میتر تانگ تیل نمونه", "fa", capacity, Entity("pumps", "پمپ‌ها و میتر",
                    new JArray(
                        Field("pump", "نام پمپ", "text"),
                        Field("meter_start", "عدد شروع میتر (لیتر)", "number"),
                        Field("meter_current", "عدد فعلی میتر (لیتر)", "number"),
                        Field("sold", "فروش میتر (لیتر)", "formula", total: true, formula: "{meter_current}-{meter_start}"),
                        Field("opening", "موجودی اول تانک (لیتر)", "number"),
                        Field("received", "دریافتی (لیتر)", "number", total: true),
                        Field("book_stock", "موجودی دفتری (لیتر)", "formula", total: true, formula: "{opening}+{received}-{sold}"),
                        Field("dip", "موجودی اندازه‌شده (لیتر)", "number"),
                        Field("variance", "کسری/اضافه (لیتر)", "formula", total: true, formula: "{dip}-{book_stock}")), data));
            case 8: // English shop + summary aggregates
                for (int i = 0; i < rows; i++)
                    data.Add(Row("item", "Sample item " + (i + 1),
                        "qty", Amount(rng, variant + i, 10),
                        "unit_price", Amount(rng, variant + i + 2, 200),
                        "paid", Amount(rng, variant + i + 4, 1000),
                        "status", rng.Pick("Paid", "Credit")));
                {
                    var spec = Spec("Sample shop database", "en", capacity, Entity("sales", "Sales",
                        new JArray(
                            Field("item", "Item", "text"),
                            Field("qty", "Quantity", "number", total: true),
                            Field("unit_price", "Unit price (AFN)", "money"),
                            Field("total", "Total (AFN)", "formula", total: true, formula: "{qty}*{unit_price}"),
                            Field("paid", "Paid (AFN)", "money", total: true),
                            Field("balance", "Balance (AFN)", "formula", total: true, formula: "{total}-{paid}"),
                            Field("status", "Status", "choice", choices: new[] { "Paid", "Credit" })), data));
                    spec["summary"] = new JObject
                    {
                        ["sheet"] = "Summary", ["title"] = "Summary",
                        ["metrics"] = new JArray(
                            new JObject { ["label"] = "Credit sales", ["entity"] = "sales", ["field"] = "status", ["aggregate"] = "countif", ["criteria"] = "Credit" },
                            new JObject { ["label"] = "Credit amount (AFN)", ["entity"] = "sales", ["field"] = "status", ["sumField"] = "total", ["aggregate"] = "sumif", ["criteria"] = "Credit" },
                            new JObject { ["label"] = "Average total (AFN)", ["entity"] = "sales", ["field"] = "total", ["aggregate"] = "average" },
                            new JObject { ["label"] = "Sales count", ["entity"] = "sales", ["aggregate"] = "count" })
                    };
                    return spec;
                }
            default: // 9: clinic appointments with lookup
            {
                var patients = new JArray();
                for (int i = 0; i < NamesFa.Length; i++)
                    patients.Add(Row("name", NamesFa[i], "phone", Phones[i % Phones.Length]));
                for (int i = 0; i < rows; i++)
                    data.Add(Row("patient", NamesFa[rng.Int(0, NamesFa.Length)],
                        "date", rng.Pick(JalaliDates),
                        "fee", Amount(rng, variant + i, 500),
                        "paid", Amount(rng, variant + i + 3, 500)));
                return Spec("دیتابیس کلینیک نمونه", "fa", capacity,
                    Entity("patients", "مریضان", new JArray(
                        Field("name", "نام مریض", "text"),
                        Field("phone", "شماره تماس", "phone")), patients),
                    Entity("appointments", "نوبت‌ها", new JArray(
                        Field("patient", "مریض", "lookup", lookupEntity: "patients", lookupField: "name"),
                        Field("date", "تاریخ", "jalali-date"),
                        Field("fee", "فیس (افغانی)", "money", total: true),
                        Field("paid", "پرداخت‌شده (افغانی)", "money", total: true),
                        Field("balance", "باقی‌مانده (افغانی)", "formula", total: true, formula: "{fee}-{paid}")), data));
            }
        }
    }

    private static void CustomCorpus()
    {
        var rng = new Rng(20261219u);
        for (int domain = 0; domain < 10; domain++)
        for (int variant = 0; variant < 90; variant++)
        {
            _cases++;
            string where = "custom domain=" + domain + " variant=" + variant;
            var json = BuildCustom(domain, rng, variant);
            List<string> errors;
            var spec = DatabaseSpecParser.Parse(json.ToString(), out errors);
            if (spec == null) { Fail(where, "parse: " + string.Join("; ", errors)); continue; }
            VerifySpec(where, spec);
        }
    }

    // ---------- corpus: Dari/English requests -> template ----------

    private static void RequestCorpus()
    {
        var requests = new Dictionary<string, string[]>
        {
            { "fuel_station", new[] { "برای تانگ تیلم دیتابیس بساز", "دیتابیس پترول فروشی", "fuel station database", "tang tel system", "فروش دیزل و پترول" } },
            { "gold_shop", new[] { "دیتابیس طلا فروشی احمد", "سیستم زرگری", "gold shop database", "tala foroshi", "اجرت ساخت و عیار طلا" } },
            { "grocery", new[] { "دیتابیس خوراکه فروشی", "مواد خوراکه دکان", "grocery shop system", "khoraka foroshi", "سوپر مارکت" } },
            { "pharmacy", new[] { "دیتابیس دواخانه", "دوا فروشی", "pharmacy database", "dawakhana system", "درملتون" } },
            { "mobile_shop", new[] { "دیتابیس موبایل فروشی", "ترمیم موبایل و فروش", "mobile shop database", "phone shop system" } },
            { "restaurant", new[] { "دیتابیس رستورانت", "هوتل و غذا فروشی", "restaurant database", "restorant system" } },
            { "school", new[] { "دیتابیس مکتب", "لیسه و شاگردان", "school database", "maktab system" } },
            { "clinic", new[] { "دیتابیس کلینیک", "شفاخانه و مریضان", "clinic database", "shifakhana" } },
            { "attendance_payroll", new[] { "حاضری و معاش کارمندان", "لیست معاش", "payroll and attendance", "hazeri system" } },
            { "shop", new[] { "دیتابیس دکان", "فروشگاه عمومی", "shop database", "dokan system" } },
        };
        string[] wrappers = { "{0}", "لطفاً {0} بساز", "{0} با قرض مشتریان", "یک {0} می‌خواهم" };
        foreach (var pair in requests)
        foreach (string phrase in pair.Value)
        foreach (string wrapper in wrappers)
        {
            _cases++;
            string text = string.Format(wrapper, phrase);
            var detected = AfghanIntent.Detect(text);
            if (detected.Template != pair.Key)
                Fail("request \"" + text + "\"",
                    "expected " + pair.Key + " got " + (detected.Template ?? "null"));
        }
    }

    // ---------- division / average guards (fixed; asserted as correct) ----------

    private static void GapTests()
    {
        // Division: {present_days}/{total_days} with total_days=0 compiles
        // with COUNT + IFERROR guards, so Excel shows blank, never #DIV/0!.
        // The evaluator likewise refuses a non-finite expected value, so no
        // false postcondition is emitted for the blank cell.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"حاضری\",\"language\":\"fa\",\"capacity\":20,\"entities\":[{" +
            "\"key\":\"attendance\",\"sheet\":\"حاضری\",\"title\":\"حاضری\",\"fields\":[" +
            "{\"key\":\"present_days\",\"label\":\"روزهای حاضر\",\"type\":\"number\"}," +
            "{\"key\":\"total_days\",\"label\":\"روزهای کاری\",\"type\":\"number\"}," +
            "{\"key\":\"pct\",\"label\":\"فیصدی حاضری\",\"type\":\"formula\"," +
            "\"formula\":\"{present_days}/{total_days}\"}]," +
            "\"rows\":[{\"present_days\":0,\"total_days\":0}]}]}", out errors);
        Check(spec != null, "gap: division spec parses", string.Join("; ", errors));
        if (spec != null)
        {
            var entity = spec.Entity("attendance");
            string compiled = DatabaseCompiler.FormulaFor(spec, entity,
                entity.Field("pct"), DatabaseCompiler.DataStartRow, 24);
            Check(compiled.Contains("IFERROR(") && compiled.Contains("COUNT("),
                "division compiled with COUNT+IFERROR guards (blank, not #DIV/0!)",
                compiled);
            double value;
            Check(!DatabaseCompiler.TryEvaluateFormula(spec, entity,
                    entity.Field("pct"), entity.Rows[0], out value),
                "evaluator refuses 0/0 expected value (cell is blank)");
        }
        // Average is guarded everywhere: empty range -> blank, not #DIV/0!.
        _eq("=IF(COUNT('فروش'!$F$5:$F$204)=0,\"\",AVERAGE('فروش'!$F$5:$F$204))",
            FormulaCatalog.Average("فروش", "F", 5, 204),
            "FormulaCatalog.Average is guarded");
        _eq(FormulaCatalog.Average("فروش", "F", 5, 204),
            FormulaCatalogue.AverageGuarded("فروش", "F", 5, 204),
            "catalogue AverageGuarded matches FormulaCatalog.Average");
        // Quoted error literals are data (lookup guard), unquoted are not.
        Check(FormulaProblem(
                "=IF(TRIM(UPPER($C5))=\"#VALUE!\",\"\",$C5)", 500) == null,
            "gap: quoted error literal is not an error token");
        Check(FormulaProblem("=SUM(#REF!)", 500) == "error/name token",
            "gap: unquoted #REF! still flagged");
    }

    // ---------- verification core ----------

    private static void VerifySpec(string where, DatabaseSpec spec)
    {
        CompiledDatabasePlan plan;
        try { plan = DatabaseCompiler.Compile(spec); }
        catch (Exception ex) { Fail(where, "compile threw " + ex.Message); return; }
        if (plan.Stages.Count == 0) Fail(where, "empty plan");
        if (plan.Stages.Select(s => s.Id).Distinct().Count() != plan.Stages.Count)
            Fail(where, "duplicate stage ids");
        int dataEnd = DatabaseCompiler.DataStartRow + spec.Capacity - 1;

        foreach (var stage in plan.Stages)
        foreach (string formula in FormulasIn(stage.Args))
        {
            _formulasChecked++;
            string problem = FormulaProblem(formula, dataEnd);
            if (problem != null) Fail(where, "formula " + problem + " :: " + formula);
        }

        // Independent recomputation of every formula field over sample rows,
        // reconciled with the compiler's own evaluator where it can evaluate.
        foreach (var entity in spec.Entities)
        foreach (var field in entity.Fields.Where(f => f.Type == "formula"))
        for (int r = 0; r < entity.Rows.Count; r++)
        {
            double? mine = Resolve(spec, entity, entity.Rows[r], field.Key, 0);
            if (mine == null) continue; // missing input -> blank by design
            _valuesReconciled++;
            if (double.IsNaN(mine.Value) || double.IsInfinity(mine.Value))
            {
                Fail(where, entity.Key + "." + field.Key + "[" + r + "] non-finite " + mine);
                continue;
            }
            double theirs;
            if (DatabaseCompiler.TryEvaluateFormula(spec, entity, field, entity.Rows[r], out theirs)
                && Math.Abs(theirs - mine.Value) > Math.Max(0.01, Math.Abs(mine.Value) * 1e-9))
                Fail(where, entity.Key + "." + field.Key + "[" + r + "] compiler=" +
                    theirs.ToString(CultureInfo.InvariantCulture) + " independent=" +
                    mine.Value.ToString(CultureInfo.InvariantCulture));
        }

        // Summary reconciliation: recompute each metric from sample rows.
        if (spec.Summary == null) return;
        foreach (var metric in spec.Summary.Metrics)
        {
            var entity = spec.Entity(metric.Entity);
            if (entity == null) { Fail(where, "summary unknown entity " + metric.Entity); continue; }
            double? expected = MetricValue(spec, entity, metric);
            if (expected == null) continue;
            _valuesReconciled++;
            var summaryStage = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
            // Zero over the samples (entity has rows) is filler:
            // the metric row must be ABSENT, unique label or not
            // (Ali's zero dashboard rows). No-sample entities
            // keep their dashboard (empty start).
            if (expected.Value == 0 && entity.Rows.Count > 0)
            {
                // Exact label cell, not substring: تعداد حاضری
                // is a substring of تعداد حاضری حاضر.
                if (summaryStage != null &&
                    ((JArray)summaryStage.Args["rows"])
                        .OfType<JArray>()
                        .Any(r => r.Count > 0 &&
                            (string)r[0] == metric.Label))
                    Fail(where, "zero summary metric shown " +
                        metric.Label);
                continue;
            }
            // The summary stage must carry a formula of the right aggregate.
            if (summaryStage == null) { Fail(where, "no summary stage"); continue; }
            string needle = metric.Aggregate == "countif" ? "COUNTIF"
                : metric.Aggregate == "sumif" ? "SUMIFS("
                : metric.Aggregate == "average" ? "AVERAGE"
                : metric.Aggregate == "count" ? "COUNTA(" : "SUM";
            // Count with cancelled-row exclusions and no required
            // anchor is a SUMPRODUCT row-presence form, not COUNTA.
            if (!FormulasIn(summaryStage.Args).Any(f => f.Contains(needle) ||
                    (metric.Aggregate == "count" &&
                     f.Contains("SUMPRODUCT("))))
                Fail(where, "summary metric " + metric.Label + " missing " + needle);
        }

        // Cross-metric identity: wherever a summary sums total, paid and
        // balance of the same entity, Σbalance must equal Σtotal − Σpaid
        // over the sample rows (قرض reconciliation).
        foreach (var group in spec.Summary.Metrics
                     .Where(m => m.Aggregate == "sum")
                     .GroupBy(m => m.Entity))
        {
            var byField = group.GroupBy(m => m.Field).ToDictionary(g => g.Key, g => g.First());
            if (!byField.ContainsKey("total") || !byField.ContainsKey("paid") ||
                !byField.ContainsKey("balance")) continue;
            var entity = spec.Entity(group.Key);
            double total = MetricValue(spec, entity, byField["total"]) ?? 0;
            double paid = MetricValue(spec, entity, byField["paid"]) ?? 0;
            double balance = MetricValue(spec, entity, byField["balance"]) ?? 0;
            _valuesReconciled++;
            // Money lines are stored rounded to whole AFN, so the identity
            // holds to within half a unit per sample row.
            if (Math.Abs(balance - (total - paid)) >
                Math.Max(0.01 + entity.Rows.Count * 0.5, Math.Abs(total) * 1e-9))
                Fail(where, "قرض identity " + group.Key + ": balance=" + balance +
                    " total-paid=" + (total - paid));
        }
    }

    private static IEnumerable<string> FormulasIn(JToken token)
    {
        if (token is JObject obj)
        {
            foreach (var prop in obj.Properties())
            {
                if (prop.Name == "formula" && prop.Value.Type == JTokenType.String)
                    yield return (string)prop.Value;
                foreach (string f in FormulasIn(prop.Value)) yield return f;
            }
        }
        else if (token is JArray array)
        {
            foreach (var item in array)
                foreach (string f in FormulasIn(item)) yield return f;
        }
    }

    private static readonly string[] AllowedFunctions =
        { "IF", "IFERROR", "COUNT", "COUNTA", "COUNTIF", "SUM", "SUMIF",
          "SUMIFS", "COUNTIFS", "AVERAGEIFS", "OR", "AND",
          "AVERAGE", "INDEX", "MATCH", "ROW", "MAX", "MIN", "ROUND",
          "SUBSTITUTE", "SUMPRODUCT", "ISNUMBER", "ISTEXT",
          // Lookup-key guard forms (error-shaped text detection).
          "ISLOGICAL", "UPPER",
          // Long-criteria (>255) and distinct-count forms.
          "LEN", "MMULT", "TRANSPOSE",
          // Typed-field validation formulas (jalali-date/phone).
          "LEFT", "MID", "RIGHT", "VALUE", "TRIM", "ISBLANK", "NOT",
          "COUNTBLANK", "MOD", "FIND", "CHOOSE", "ABS", "INT", "TEXT" };

    /// <summary>Formula syntax invariants; returns a problem or null.</summary>
    private static string FormulaProblem(string formula, int dataEnd)
    {
        if (string.IsNullOrEmpty(formula) || !formula.StartsWith("=")) return "no leading =";
        // Strip quoted literals (criteria / "") before structural checks:
        // the lookup guard compares cell text against quoted error
        // literals ("#N/A", "#VALUE!", ...) to tell error-shaped text
        // from a real error value, so those quoted literals are data,
        // not error/name tokens. Only unquoted tokens are problems.
        string bare = Regex.Replace(formula, "\"(?:[^\"]|\"\")*\"", "\"\"");
        if (bare.Contains("#REF") || bare.Contains("#VALUE") ||
            bare.Contains("_xlfn")) return "error/name token";
        int depth = 0;
        foreach (char c in bare)
        {
            if (c == '(') depth++;
            else if (c == ')' && --depth < 0) return "unbalanced parens";
            else if (c == ';') return "semicolon separator (canonical is comma)";
        }
        if (depth != 0) return "unbalanced parens";
        foreach (string fn in FormulaCatalog.FunctionsUsed(formula))
        {
            if (!AllowedFunctions.Contains(fn)) return "function not in catalogue: " + fn;
            if (!formula.Contains(fn + "(")) return "non-canonical function case: " + fn;
        }
        if (!FormulaCatalog.IsCompatibleWith(formula, FormulaCatalog.MinOfficeMajor))
            return "not Office-2013 compatible";
        foreach (Match m in Regex.Matches(bare, @"\$?([A-Z]{1,3})\$?([0-9]+)"))
        {
            int col = 0;
            foreach (char c in m.Groups[1].Value) col = col * 26 + (c - 'A' + 1);
            int row = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (col > 26) return "column out of bounds: " + m.Value;
            if (row < 1 || row > Math.Max(dataEnd, 600)) return "row out of bounds: " + m.Value;
        }
        // Sheet references must be quoted ('فروش'!$F$5) so Dari names parse.
        foreach (Match m in Regex.Matches(bare, @"(.)!"))
            if (m.Groups[1].Value != "'") return "unquoted sheet reference";
        return null;
    }

    // ---------- independent evaluator (separate from compiler code) ----------

    // Sample-row text of a field, resolving a computed autoFrom
    // helper (unit) through its lookup: rows carry no stored token.
    private static string TokenText(DatabaseSpec spec, DbEntity entity,
        JObject row, string key)
    {
        var token = row[key];
        if (token != null && token.Type != JTokenType.Null)
            return token.ToString();
        var field = entity.Field(key);
        if (field == null || field.AutoFromEntity == null) return null;
        var target = spec.Entity(field.AutoFromEntity);
        if (target == null) return null;
        var lookup = entity.Fields.FirstOrDefault(x =>
            x.Type == "lookup" && x.LookupEntity == target.Key &&
            x.LookupField == field.AutoFromMatchField);
        if (lookup == null || row[lookup.Key] == null) return null;
        string wanted = row[lookup.Key].ToString();
        var targetRow = target.Rows.FirstOrDefault(tr =>
            tr[field.AutoFromMatchField] != null &&
            tr[field.AutoFromMatchField].ToString() == wanted);
        var pulled = targetRow == null ? null
            : targetRow[field.AutoFromValueField];
        return pulled == null || pulled.Type == JTokenType.Null
            ? null : pulled.ToString();
    }

    private static double? Resolve(DatabaseSpec spec, DbEntity entity, JObject row,
        string fieldKey, int depth)
    {
        if (depth > 12) return null;
        var field = entity.Field(fieldKey);
        if (field == null) return null;
        if (field.IsAggregate)
        {
            // Independent derived-stock recomputation: base +/- movement
            // rows matched on the self key, excluded statuses skipped.
            string selfKey = TokenText(spec, entity, row,
                field.AggregateSelfMatchField);
            if (selfKey == null) return null;
            double total = 0;
            if (field.AggregateBaseField != null)
            {
                double? baseValue = Resolve(spec, entity, row,
                    field.AggregateBaseField, depth + 1);
                if (baseValue == null) return null;
                total = baseValue.Value;
            }
            foreach (var term in field.AggregateTerms)
            {
                var target = spec.Entity(term.Entity);
                if (target == null) return null;
                string[] excluded = term.ExcludeValues;
                string excludeField = term.ExcludeField;
                if (excludeField == null)
                {
                    var status = AccountingSemantics.ExcludedStatusField(target, out excluded);
                    if (status != null) excludeField = status.Key;
                }
                double termSum = 0;
                foreach (var movement in target.Rows)
                {
                    if (TokenText(spec, target, movement,
                            term.MatchField) != selfKey) continue;
                    if (term.AlsoMatchField != null &&
                        term.AlsoSelfField != null &&
                        TokenText(spec, target, movement,
                            term.AlsoMatchField) !=
                            TokenText(spec, entity, row,
                                term.AlsoSelfField))
                        continue;
                    if (term.Also2MatchField != null &&
                        term.Also2SelfField != null &&
                        TokenText(spec, target, movement,
                            term.Also2MatchField) !=
                            TokenText(spec, entity, row,
                                term.Also2SelfField))
                        continue;
                    if (term.ExtraMatches != null &&
                        term.ExtraMatches.Any(x =>
                            TokenText(spec, target, movement, x.Key) !=
                                TokenText(spec, entity, row, x.Value)))
                        continue;
                    string excludeText = excludeField == null ? null
                        : TokenText(spec, target, movement, excludeField);
                    if (excludeText != null && excluded != null &&
                        excluded.Contains(excludeText.Trim()))
                        continue;
                    if (term.ValueField == null) { termSum += 1; continue; }
                    double? value = Resolve(spec, target, movement,
                        term.ValueField, depth + 1);
                    if (value != null) termSum += value.Value;
                }
                total += term.Sign * termSum;
            }
            return AccountingSemantics.RoundMoney(entity, field, total);
        }
        if (field.Type == "formula")
        {
            var parser = new Eval(field.Formula, key =>
                Resolve(spec, entity, row, key, depth + 1));
            double? value = parser.Run();
            return value == null ? (double?)null
                : AccountingSemantics.RoundMoney(entity, field, value.Value);
        }
        if (field.AutoFromEntity != null)
        {
            var target = spec.Entity(field.AutoFromEntity);
            var lookup = entity.Fields.FirstOrDefault(f =>
                f.Type == "lookup" && f.LookupEntity == target.Key);
            if (lookup == null || row[lookup.Key] == null) return null;
            string wanted = row[lookup.Key].ToString();
            var targetRow = target.Rows.FirstOrDefault(tr =>
                tr[field.AutoFromMatchField] != null &&
                tr[field.AutoFromMatchField].ToString() == wanted);
            if (targetRow == null) return null;
            return Resolve(spec, target, targetRow, field.AutoFromValueField, depth + 1);
        }
        var token = row[fieldKey];
        if (token == null || token.Type == JTokenType.Null) return null;
        if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            return Convert.ToDouble(token, CultureInfo.InvariantCulture);
        return null;
    }

    private sealed class Eval
    {
        private readonly string _text;
        private readonly Func<string, double?> _resolve;
        private int _pos;
        public Eval(string text, Func<string, double?> resolve)
        {
            _text = text ?? "";
            _resolve = resolve;
        }
        public double? Run()
        {
            double? value = Expr();
            Skip();
            return _pos == _text.Length ? value : null;
        }
        private void Skip() { while (_pos < _text.Length && _text[_pos] == ' ') _pos++; }
        private double? Expr()
        {
            double? left = Term();
            while (true)
            {
                Skip();
                if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-'))
                {
                    char op = _text[_pos++];
                    double? right = Term();
                    if (left == null || right == null) left = null;
                    else left = op == '+' ? left + right : left - right;
                }
                else return left;
            }
        }
        private double? Term()
        {
            double? left = Factor();
            while (true)
            {
                Skip();
                if (_pos < _text.Length && (_text[_pos] == '*' || _text[_pos] == '/'))
                {
                    char op = _text[_pos++];
                    double? right = Factor();
                    if (left == null || right == null) left = null;
                    else if (op == '/')
                        left = right.Value == 0 ? (double?)null : left / right;
                    else left = left * right;
                }
                else return left;
            }
        }
        private double? Factor()
        {
            Skip();
            if (_pos >= _text.Length) return null;
            char c = _text[_pos];
            if (c == '-') { _pos++; double? v = Factor(); return v == null ? null : -v; }
            if (c == '(')
            {
                _pos++;
                double? v = Expr();
                Skip();
                if (_pos < _text.Length && _text[_pos] == ')') _pos++;
                return v;
            }
            if (c == '{')
            {
                int end = _text.IndexOf('}', _pos);
                if (end < 0) { _pos = _text.Length; return null; }
                string key = _text.Substring(_pos + 1, end - _pos - 1);
                _pos = end + 1;
                return _resolve(key);
            }
            int start = _pos;
            while (_pos < _text.Length &&
                   (char.IsDigit(_text[_pos]) || _text[_pos] == '.')) _pos++;
            double number;
            return double.TryParse(_text.Substring(start, _pos - start),
                NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                ? (double?)number : null;
        }
    }

    private static double? MetricValue(DatabaseSpec spec, DbEntity entity, DbMetric metric)
    {
        switch (metric.Aggregate)
        {
            case "count":
            {
                // Mirror the compiler's CountAnyField: a row counts
                // when ANY typed (non-computed) field is filled,
                // cancelled rows excluded. Counting only the first
                // text field read 0 for entities whose samples
                // leave that field blank (gov attendance/leave),
                // while Excel correctly counts the rows.
                var typed = entity.Fields
                    .Where(f => !f.IsComputed).ToList();
                if (typed.Count == 0)
                    typed = new List<DbField> { entity.Fields[0] };
                return entity.Rows.Count(r =>
                    !AccountingSemantics.IsExcludedRow(entity, r) &&
                    typed.Any(f => r[f.Key] != null &&
                        r[f.Key].Type != JTokenType.Null &&
                        r[f.Key].ToString().Length > 0));
            }
            case "sum":
            case "average":
            {
                var values = entity.Rows
                    .Where(r => !AccountingSemantics.IsExcludedRow(entity, r))
                    .Select(r => Resolve(spec, entity, r, metric.Field, 0))
                    .Where(v => v != null).Select(v => v.Value).ToList();
                if (metric.Aggregate == "sum") return values.Sum();
                return values.Count == 0 ? (double?)null : values.Average();
            }
            case "countif":
            {
                // Cancelled rows leave counts unless explicitly counted.
                string[] excludedValues;
                var statusField = AccountingSemantics.ExcludedStatusField(
                    entity, out excludedValues);
                bool explicitExcluded = statusField != null &&
                    metric.Field == statusField.Key &&
                    excludedValues.Contains(metric.Criteria);
                return entity.Rows.Count(r => r[metric.Field] != null &&
                    r[metric.Field].ToString() == metric.Criteria &&
                    (explicitExcluded ||
                     !AccountingSemantics.IsExcludedRow(entity, r)));
            }
            case "sumif":
                return entity.Rows
                    .Where(r => !AccountingSemantics.IsExcludedRow(entity, r))
                    .Where(r => r[metric.Field] != null &&
                                r[metric.Field].ToString() == metric.Criteria)
                    .Select(r => Resolve(spec, entity, r, metric.SumField, 0))
                    .Where(v => v != null).Sum(v => v.Value);
            default:
                return null;
        }
    }
}
