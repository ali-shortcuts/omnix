using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Lane 9 (price snapshot): نرخ ثابت هر فروش. Changing an item/menu/
// medicine/phone price must never rewrite past sales in shop, grocery
// (خوراکه فروشی), pharmacy (دواخانه), mobile_shop (موبایل فروشی),
// restaurant (رستورانت) — nor the same flaw in clinic prescriptions or
// payroll base salary. Each transaction row stores its own rate; the
// live نرخ فعلی helper only defaults a new row; totals read the snapshot.
internal static class LanePriceTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(LanePriceTests).Assembly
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
        Check(spec != null, "price template loads: " + name, string.Join("; ", errors));
        return spec;
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static JToken Cell(CompiledDatabasePlan plan, string entityKey, int row, int col)
    {
        var stage = plan.Stages.FirstOrDefault(s => s.Id == "db-create-" + entityKey);
        if (stage == null) return null;
        return ((JArray)stage.Args["rows"])[row][col];
    }

    private static string FormulaAt(CompiledDatabasePlan plan, string entityKey, int row, int col)
    {
        var cell = Cell(plan, entityKey, row, col) as JObject;
        return cell == null ? null : (string)cell["formula"];
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        TemplateSnapshots();
        AuditOtherTemplates();
        CustomSnapshotSpecs();
        ValidatorGuard();
        PrimitiveSnapshots();
    }

    // template, catalogue entity, catalogue price field, transaction
    // entity, snapshot key, total key, row-0 snapshot, row-0 total
    private static readonly string[][] Cases =
    {
        new[] { "shop", "products", "sell_price", "sales", "unit_price", "total", "3200", "3200" },
        new[] { "grocery", "goods", "sell_price", "sales", "unit_price", "total", "1600", "1600" },
        new[] { "pharmacy", "medicines", "sell_price", "sales", "unit_price", "total", "50", "100" },
        new[] { "mobile_shop", "phones", "sell_price", "sales", "price", "total", "14000", "13500" },
        new[] { "restaurant", "menu", "price", "orders", "unit_price", "total", "250", "500" },
        new[] { "clinic", "medicine", "price", "prescriptions", "unit_price", "total", "50", "100" },
        new[] { "attendance_payroll", "employees", "base_salary", "payroll", "base", "net", "35000", "35000" },
    };

    private static void TemplateSnapshots()
    {
        foreach (var c in Cases)
        {
            string template = c[0], catalogue = c[1], priceField = c[2];
            string txn = c[3], snapshotKey = c[4], totalKey = c[5];
            double expectedSnapshot = double.Parse(c[6]);
            double expectedTotal = double.Parse(c[7]);
            var spec = Load(template);
            if (spec == null) continue;
            var entity = spec.Entity(txn);
            var snapshot = entity.Field(snapshotKey);
            var helper = entity.Field(snapshotKey + "_current");
            Check(snapshot != null && snapshot.SnapshotFromEntity == catalogue &&
                  snapshot.SnapshotFromValueField == priceField && !snapshot.IsComputed,
                "price " + template + ": snapshot field stored, not computed");
            Check(snapshot != null && (snapshot.Label.Contains("نرخ ثابت") ||
                                       snapshot.Label.Contains("معاش ثابت")),
                "price " + template + ": fa snapshot heading",
                snapshot == null ? null : snapshot.Label);
            Check(helper != null && helper.IsSnapshotHelper &&
                  helper.AutoFromEntity == catalogue && !helper.Total &&
                  (helper.Label.Contains("نرخ فعلی") || helper.Label.Contains("معاش فعلی")),
                "price " + template + ": live current-price helper heading",
                helper == null ? null : helper.Label);
            Check(helper != null && snapshot != null &&
                  entity.FieldIndex(helper.Key) == entity.FieldIndex(snapshotKey) - 1,
                "price " + template + ": helper immediately before snapshot");
            var total = entity.Field(totalKey);
            Check(total != null && (total.Formula ?? "").Contains("{" + snapshotKey + "}") &&
                  !(total.Formula ?? "").Contains("{" + snapshotKey + "_current}"),
                "price " + template + ": total reads snapshot, never helper",
                total == null ? null : total.Formula);

            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
                "price " + template + ": stage bound", plan.Stages.Count + " stages");
            int snapshotCol = entity.FieldIndex(snapshotKey);
            int helperCol = entity.FieldIndex(snapshotKey + "_current");
            int totalCol = entity.FieldIndex(totalKey);
            var snapshotCell = Cell(plan, txn, 0, snapshotCol);
            Check(snapshotCell != null && snapshotCell.Type != JTokenType.Object &&
                  Convert.ToDouble(snapshotCell) == expectedSnapshot,
                "price " + template + ": snapshot cell is the stored literal",
                snapshotCell == null ? null : snapshotCell.ToString());
            string helperFormula = FormulaAt(plan, txn, 0, helperCol);
            Check(helperFormula != null && helperFormula.Contains("INDEX(") &&
                  helperFormula.Contains("MATCH("),
                "price " + template + ": helper defaults new rows live", helperFormula);
            string totalFormula = FormulaAt(plan, txn, 0, totalCol);
            string snapshotRef = "$" + DatabaseCompiler.ColumnLetter(snapshotCol + 1) + "5";
            string helperRef = "$" + DatabaseCompiler.ColumnLetter(helperCol + 1) + "5";
            Check(totalFormula != null && totalFormula.Contains(snapshotRef) &&
                  !totalFormula.Contains(helperRef),
                "price " + template + ": total formula uses snapshot column", totalFormula);
            double evaluated;
            Check(DatabaseCompiler.TryEvaluateFormula(spec, entity, total,
                      entity.Rows[0], out evaluated) && evaluated == expectedTotal,
                "price " + template + ": row-0 total", evaluated.ToString());

            // The decision under test: raise the catalogue price tenfold
            // and rebuild — the past row's snapshot and total must not move.
            var catalogueEntity = spec.Entity(catalogue);
            catalogueEntity.Rows[0][priceField] = 999999;
            var rebuilt = DatabaseCompiler.Compile(spec);
            var afterCell = Cell(rebuilt, txn, 0, snapshotCol);
            Check(afterCell != null && afterCell.Type != JTokenType.Object &&
                  Convert.ToDouble(afterCell) == expectedSnapshot,
                "price " + template + ": price change leaves past snapshot unchanged",
                afterCell == null ? null : afterCell.ToString());
            double afterTotal;
            Check(DatabaseCompiler.TryEvaluateFormula(spec, entity, total,
                      entity.Rows[0], out afterTotal) && afterTotal == expectedTotal,
                "price " + template + ": price change leaves past total unchanged",
                afterTotal.ToString());
            Check(FormulaAt(rebuilt, txn, 0, totalCol) == totalFormula,
                "price " + template + ": total formula unchanged after price change");
        }

        // Sheet note teaches the rule in fa.
        var shop = Load("shop");
        if (shop != null)
            Check(DesignSystem.NotesText(shop).Contains("نرخ ثابت هر فروش"),
                "price: fa sheet note explains snapshot");
        string prompt = DatabaseTemplates.PromptSection();
        Check(prompt.Contains("snapshotFrom") && prompt.Contains("نرخ ثابت هر فروش") &&
              prompt.Contains("Fixed rate for this sale (AFN)"),
            "price: prompt teaches snapshotFrom fa/en");
    }

    private static void AuditOtherTemplates()
    {
        // No shipped template may let a live money pull feed totals; the
        // only money autoFrom columns left are نرخ فعلی helpers.
        foreach (string name in DatabaseTemplates.Names)
        {
            var spec = Load(name);
            if (spec == null) continue;
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.AutoFromEntity == null || field.Type != "money") continue;
                    Check(field.IsSnapshotHelper && !field.Total &&
                          !entity.Fields.Any(f => f.Type == "formula" &&
                              (f.Formula ?? "").Contains("{" + field.Key + "}")),
                        "price audit " + name + ": live money pull is helper-only (" +
                        entity.Key + "." + field.Key + ")");
                }
        }
        // Already-snapshot templates stay typed per row (no catalogue pull).
        var fuel = Load("fuel_station");
        if (fuel != null)
        {
            var rate = fuel.Entity("daily_sales").Field("rate");
            Check(rate != null && rate.AutoFromEntity == null && !rate.IsComputed,
                "price audit fuel: daily rate typed snapshot");
            var creditRate = fuel.Entity("credit_sales").Field("rate");
            Check(creditRate != null && creditRate.AutoFromEntity == null,
                "price audit fuel: credit rate typed snapshot");
        }
        var gold = Load("gold_shop");
        if (gold != null)
        {
            var rate = gold.Entity("sales").Field("rate_per_gram");
            Check(rate != null && rate.AutoFromEntity == null && !rate.IsComputed,
                "price audit gold: per-gram rate typed snapshot");
        }
        var school = Load("school");
        if (school != null)
        {
            var fee = school.Entity("students").Field("fee");
            Check(fee != null && fee.AutoFromEntity == null && !fee.IsComputed,
                "price audit school: student fee typed snapshot");
        }
    }

    private static void CustomSnapshotSpecs()
    {
        // fa custom spec: sample row omits the snapshot -> filled once
        // from the current price; later catalogue edits cannot move it.
        var fa = Parse(
            "{\"title\":\"دیتابیس دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"چای (نمونه)\",\"sell_price\":450}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش فی واحد (افغانی)\",\"type\":\"money\"," +
            "\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"sell_price\"}}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\",\"formula\":\"{qty}*{unit_price}\",\"total\":true}]," +
            "\"rows\":[{\"good\":\"چای (نمونه)\",\"qty\":2}]}]}",
            "price custom fa: snapshot spec parses");
        if (fa != null)
        {
            var sales = fa.Entity("sales");
            Check(Convert.ToDouble(sales.Rows[0]["unit_price"]) == 450,
                "price custom fa: omitted snapshot defaults to current price");
            var helper = sales.Field("unit_price_current");
            Check(helper != null && helper.Label == "نرخ فعلی (افغانی)",
                "price custom fa: derived helper heading",
                helper == null ? null : helper.Label);
            fa.Entity("goods").Rows[0]["sell_price"] = 900;
            var plan = DatabaseCompiler.Compile(fa);
            var cell = Cell(plan, "sales", 0, sales.FieldIndex("unit_price"));
            Check(cell != null && cell.Type != JTokenType.Object &&
                  Convert.ToDouble(cell) == 450,
                "price custom fa: past sale frozen after price change");
            double total;
            Check(DatabaseCompiler.TryEvaluateFormula(fa, sales, sales.Field("total"),
                      sales.Rows[0], out total) && total == 900,
                "price custom fa: past total frozen", total.ToString());
        }

        // en + mixed AFN/USD: headings name both currencies, summary
        // splits per currency, helper derives (USD) from the snapshot.
        var en = Parse(
            "{\"title\":\"Shop\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Item\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"Sell price (USD)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"Tea (sample)\",\"sell_price\":6}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"item\",\"label\":\"Item\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"items\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}," +
            "{\"key\":\"unit_price\",\"label\":\"Fixed rate for this sale (USD)\",\"type\":\"money\"," +
            "\"snapshotFrom\":{\"entity\":\"items\",\"matchField\":\"name\",\"valueField\":\"sell_price\"}}," +
            "{\"key\":\"total\",\"label\":\"Total (USD)\",\"type\":\"formula\",\"formula\":\"{qty}*{unit_price}\",\"total\":true}]," +
            "\"rows\":[{\"item\":\"Tea (sample)\",\"qty\":3,\"unit_price\":5}]}]}",
            "price custom en: USD snapshot spec parses");
        if (en != null)
        {
            var sales = en.Entity("sales");
            var helper = sales.Field("unit_price_current");
            Check(helper != null && helper.Label == "Current rate (USD)",
                "price custom en: helper keeps USD, never AFN",
                helper == null ? null : helper.Label);
            en.Entity("items").Rows[0]["sell_price"] = 60;
            double total;
            Check(DatabaseCompiler.TryEvaluateFormula(en, sales, sales.Field("total"),
                      sales.Rows[0], out total) && total == 15,
                "price custom en: past USD total frozen", total.ToString());
            Check(DesignSystem.NotesText(en).Contains("fixed rate"),
                "price custom en: sheet note explains snapshot");
        }

        string mixedJson =
            "{\"title\":\"صرافی و دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی/دالر)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"چای (نمونه)\",\"sell_price\":450}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\",\"choices\":[\"افغانی\",\"دالر\"]}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (افغانی/دالر)\",\"type\":\"money\"," +
            "\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"sell_price\"," +
            "\"currentLabel\":\"نرخ فعلی جنس (افغانی/دالر)\"}}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی/دالر)\",\"type\":\"formula\",\"formula\":\"{qty}*{unit_price}\",\"total\":true}," +
            "{\"key\":\"paid\",\"label\":\"پرداخت‌شده (افغانی/دالر)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"balance\",\"label\":\"باقی‌مانده (افغانی/دالر)\",\"type\":\"formula\",\"formula\":\"{total}-{paid}\",\"total\":true}]," +
            "\"rows\":[{\"good\":\"چای (نمونه)\",\"qty\":1,\"currency\":\"افغانی\",\"unit_price\":450,\"paid\":450}," +
            "{\"good\":\"چای (نمونه)\",\"qty\":1,\"currency\":\"دالر\",\"unit_price\":6,\"paid\":0}]}]}";
        // One catalogue price cannot default both currencies: rejected
        // with the per-currency fix; typed نرخ ثابت per row stays legal.
        List<string> mixedErrors;
        var mixedBad = DatabaseSpecParser.Parse(mixedJson, out mixedErrors);
        Check(mixedBad == null && mixedErrors.Any(e =>
                  e.Contains("cannot default both currencies")),
            "price mixed: snapshotFrom across AFN/USD rejected",
            string.Join("; ", mixedErrors));
        var mixed = Parse(mixedJson.Replace(
                ",\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"sell_price\"," +
                "\"currentLabel\":\"نرخ فعلی جنس (افغانی/دالر)\"}", ""),
            "price mixed: typed AFN/USD snapshot spec parses");
        if (mixed != null)
        {
            var labels = mixed.Summary.Metrics.Select(m => m.Label).ToList();
            Check(labels.Any(l => l.Contains("[افغانی]")) &&
                  labels.Any(l => l.Contains("[دالر]")),
                "price mixed: summary split per currency, never combined",
                string.Join(" | ", labels));
            Check(mixed.Entity("sales").Field("unit_price_current") == null,
                "price mixed: no ambiguous current-price helper across currencies");
        }
    }

    private static void ValidatorGuard()
    {
        List<string> errors;
        string liveFeedingTotal =
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"چای\",\"sell_price\":450}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"unit_price\",\"label\":\"قیمت فی واحد (افغانی)\",\"type\":\"money\"," +
            "\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"sell_price\"}}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\",\"formula\":\"{qty}*{unit_price}\",\"total\":true}]," +
            "\"rows\":[{\"good\":\"چای\",\"qty\":1}]}]}";
        var bad = DatabaseSpecParser.Parse(liveFeedingTotal, out errors);
        Check(bad == null && errors.Any(e => e.Contains("snapshotFrom") &&
                                             e.Contains("نرخ ثابت هر فروش")),
            "price guard: live money pull feeding total rejected with fix",
            string.Join("; ", errors));

        // Live display-only pull stays legal.
        var displayOnly = Parse(liveFeedingTotal
            .Replace("\"formula\":\"{qty}*{unit_price}\"", "\"formula\":\"{qty}*{qty}\"")
            .Replace(",\"total\":true}],\"rows\":[{\"good\":\"چای\",\"qty\":1}]}]}",
                     "}],\"rows\":[{\"good\":\"چای\",\"qty\":1}]}]}"),
            "price guard: live display-only pull parses");
        Check(displayOnly != null, "price guard: display-only spec usable");

        var badSnapshot = DatabaseSpecParser.Parse(
            liveFeedingTotal.Replace("\"autoFrom\"", "\"snapshotFrom\"")
                .Replace("\"valueField\":\"sell_price\"", "\"valueField\":\"missing\""),
            out errors);
        Check(badSnapshot == null && errors.Any(e => e.Contains("snapshotFrom valueField")),
            "price guard: snapshot valueField must exist", string.Join("; ", errors));

        var stringSnapshot = DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"language\":\"en\",\"entities\":[{\"key\":\"a\",\"sheet\":\"A\"," +
            "\"title\":\"A\",\"fields\":[{\"key\":\"price\",\"label\":\"Price\",\"type\":\"money\"," +
            "\"snapshotFrom\":\"goods\"}]}]}", out errors);
        Check(stringSnapshot == null &&
              errors.Any(e => e.Contains("snapshotFrom must be an object")),
            "price guard: snapshotFrom as string is named, not dropped",
            string.Join("; ", errors));
    }

    private static void PrimitiveSnapshots()
    {
        var fa = Parse(
            "{\"title\":\"دیتابیس دکان\",\"language\":\"fa\"," +
            "\"compose\":[\"product\",\"customer\",\"supplier\",\"sale\",\"purchase\",\"payment\"]}",
            "price primitive fa: compose parses");
        if (fa != null)
        {
            var sale = fa.Entity("sale");
            var rate = sale.Field("rate");
            var helper = sale.Field("rate_current");
            Check(rate != null && rate.SnapshotFromEntity == "product" &&
                  rate.Label.Contains("نرخ ثابت هر فروش"),
                "price primitive fa: sale rate snapshot heading",
                rate == null ? null : rate.Label);
            Check(helper != null && helper.Label.Contains("نرخ فعلی جنس"),
                "price primitive fa: sale current helper",
                helper == null ? null : helper.Label);
            var purchase = fa.Entity("purchase");
            var buyRate = purchase.Field("rate");
            var buyHelper = purchase.Field("rate_current");
            Check(buyRate != null && buyRate.Label.Contains("نرخ ثابت هر خرید") &&
                  buyHelper != null && buyHelper.Label.Contains("نرخ فعلی خرید"),
                "price primitive fa: purchase rate snapshot + helper");
            var plan = DatabaseCompiler.Compile(fa);
            var cell = Cell(plan, "sale", 0, sale.FieldIndex("rate"));
            Check(cell != null && cell.Type != JTokenType.Object &&
                  Convert.ToDouble(cell) == 100,
                "price primitive fa: sample sale rate stored");
        }

        var en = Parse(
            "{\"title\":\"Shop system\",\"language\":\"en\"," +
            "\"compose\":[\"product\",\"customer\",\"supplier\",\"sale\",\"purchase\",\"payment\"]}",
            "price primitive en: compose parses");
        if (en != null)
        {
            var sale = en.Entity("sale");
            Check(sale.Field("rate").Label == "Fixed rate for this sale (AFN)" &&
                  sale.Field("rate_current").Label == "Current item rate (AFN)",
                "price primitive en: sale headings");
            var purchase = en.Entity("purchase");
            Check(purchase.Field("rate").Label == "Fixed rate for this purchase (AFN)" &&
                  purchase.Field("rate_current").Label == "Current buy rate (AFN)",
                "price primitive en: purchase headings");
        }

        // Sale without the product digit: companion completion (db/skill
        // lane) adds the product catalogue, so the rate is the snapshot
        // نرخ ثابت هر فروش with the live helper — past sales stay frozen
        // either way. (The typed-rate downgrade in CompositionPrimitives
        // remains for compositions with no catalogue entity at all.)
        var alone = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"compose\":[\"sale\",\"payment\"]}",
            "price primitive: sale alone parses");
        if (alone != null)
        {
            var sale = alone.Entity("sale");
            Check(alone.Entity("product") != null &&
                  sale.Field("rate") != null &&
                  sale.Field("rate").SnapshotFromEntity == "product" &&
                  sale.Field("rate_current") != null,
                "price primitive: sale alone completes catalogue -> snapshot rate + helper");
        }
    }
}
