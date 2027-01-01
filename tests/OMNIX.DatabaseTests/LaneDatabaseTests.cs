using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Lane-2 (database/Afghan) deep-audit regressions: compiled-plan invariants
// SubmitCompiled/ExcelTableBuilder enforce in real Excel, cancelled-row
// semantics, Dari lexicon boundaries, skill slicing, gov cumulative fields.
internal static class LaneDatabaseTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(LaneDatabaseTests).Assembly
                   .GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null) throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
    }

    private static DatabaseSpec Load(string name, JObject parameters = null)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name, parameters ?? new JObject(),
            out errors, TemplateReader);
        Check(spec != null, "lane template loads: " + name, string.Join("; ", errors));
        return spec;
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static string SummaryFormula(CompiledDatabasePlan plan, int metricIndex)
    {
        var stage = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        if (stage == null) return "";
        var rows = (JArray)stage.Args["rows"];
        var cell = rows[metricIndex][1] as JObject;
        return cell == null ? "" : (string)cell["formula"] ?? "";
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        CompiledPlanInvariants();
        CancelledSemantics();
        AggregateAndAutoFrom();
        TemplateStatusAndGold();
        IntentAndForbidden();
        SkillGateAndSlicing();
        GovCumulative();
        CurrencyHeadingAndTemplateLanguage();
    }

    // Every shipped template + a long-key custom spec must satisfy the
    // invariants ExecutionPlan.SubmitCompiled + ExcelTableBuilder.ValidatePlan
    // enforce before any write in real Excel (unique headers, <=24 headers,
    // <=50 rows, <=512 cells, <=32000 arg chars, stage ids <=40 unique).
    private static void CompiledPlanInvariants()
    {
        foreach (string name in DatabaseTemplates.Names)
        {
            var spec = Load(name);
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.All(s => s.Id.Length <= 40),
                "lane plan " + name + ": stage ids <=40",
                string.Join(",", plan.Stages.Where(s => s.Id.Length > 40)
                    .Select(s => s.Id)));
            Check(plan.Stages.Select(s => s.Id).Distinct().Count() ==
                  plan.Stages.Count,
                "lane plan " + name + ": stage ids unique");
            foreach (var stage in plan.Stages.Where(s => s.Tool == "create_data_table"))
            {
                var headers = ((JArray)stage.Args["headers"])
                    .Select(h => (string)h).ToList();
                var rows = (JArray)stage.Args["rows"];
                Check(headers.Count <= 24 && rows.Count <= 50 &&
                      (rows.Count + 1) * headers.Count <= 512,
                    "lane plan " + name + " " + stage.Id + ": table bounds",
                    headers.Count + " headers, " + rows.Count + " rows");
                Check(headers.Select(h => h.Trim())
                          .Distinct(StringComparer.OrdinalIgnoreCase).Count() ==
                      headers.Count,
                    "lane plan " + name + " " + stage.Id + ": headers unique",
                    string.Join("|", headers));
                Check(stage.Args.ToString(Formatting.None).Length <= 32000,
                    "lane plan " + name + " " + stage.Id + ": args <=32000 chars",
                    stage.Args.ToString(Formatting.None).Length.ToString());
            }
            Check(plan.Stages.All(s => s.Checks != null &&
                      s.Checks.Count >= 1 && s.Checks.Count <= 12),
                "lane plan " + name + ": 1-12 checks per stage");
        }

        // Long (but legal) entity/field keys must not push stage ids past 40.
        var longSpec = Parse(
            "{\"title\":\"دیتابیس آزمایشی\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"a_very_long_entity_key_for_testing_123\",\"sheet\":\"جدول\",\"title\":\"جدول\"," +
            "\"fields\":[{\"key\":\"a_very_long_field_key_for_testing_1234\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"a_very_long_field_key_for_testing_1234\":\"نمونه\",\"amount\":10}]}]}",
            "lane plan: long-key spec parses");
        if (longSpec != null)
        {
            var plan = DatabaseCompiler.Compile(longSpec);
            Check(plan.Stages.All(s => s.Id.Length <= 40),
                "lane plan: long keys keep stage ids <=40",
                string.Join(",", plan.Stages.Where(s => s.Id.Length > 40)
                    .Select(s => s.Id)));
            Check(plan.Stages.Select(s => s.Id).Distinct().Count() ==
                  plan.Stages.Count,
                "lane plan: long-key stage ids unique");
        }

        // A choice list longer than the 50-row table bound must be a repair
        // hint at compile time, not a dead build inside Excel.
        string choices = string.Join(",", Enumerable.Range(1, 60)
            .Select(i => "\"گزینه " + i + " طولانی برای فهرست مرجع\""));
        var bigList = Parse(
            "{\"title\":\"دیتابیس\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"kind\",\"label\":\"نوع\",\"type\":\"choice\",\"choices\":[" +
            choices + "]}],\"rows\":[]}]}",
            "lane plan: 60-choice spec parses");
        if (bigList != null)
        {
            string error = null;
            try { DatabaseCompiler.Compile(bigList); }
            catch (ArgumentException ex) { error = ex.Message; }
            Check(error != null && error.Contains("Fix:"),
                "lane plan: oversized reference list is a repair hint", error);
        }
    }

    private static void CancelledSemantics()
    {
        // Two status-like fields: BOTH must exclude (sale لغو and soft-delete).
        var spec = Parse(
            "{\"title\":\"دیتابیس فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"لغو\"]}," +
            "{\"key\":\"record_state\",\"label\":\"حالت ثبت\",\"type\":\"choice\",\"choices\":[\"فعال\",\"حذف‌شده\"]}]," +
            "\"rows\":[{\"item\":\"الف (نمونه)\",\"total\":100,\"status\":\"تکمیل\",\"record_state\":\"فعال\"}," +
            "{\"item\":\"ب (نمونه)\",\"total\":50,\"status\":\"لغو\",\"record_state\":\"فعال\"}," +
            "{\"item\":\"ج (نمونه)\",\"total\":70,\"status\":\"تکمیل\",\"record_state\":\"حذف‌شده\"}]}]," +
            "\"summary\":{\"metrics\":[" +
            "{\"label\":\"مجموع فروش\",\"entity\":\"sales\",\"field\":\"total\",\"aggregate\":\"sum\"}," +
            "{\"label\":\"تعداد فروش\",\"entity\":\"sales\",\"aggregate\":\"count\"}," +
            "{\"label\":\"تعداد تکمیل\",\"entity\":\"sales\",\"field\":\"status\",\"criteria\":\"تکمیل\",\"aggregate\":\"countif\"}," +
            "{\"label\":\"مجموع لغو\",\"entity\":\"sales\",\"field\":\"status\",\"criteria\":\"لغو\",\"sumField\":\"total\",\"aggregate\":\"sumif\"}]}}",
            "lane cancelled: two-status spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        string sum = SummaryFormula(plan, 0);
        Check(sum.Contains("<>لغو") && sum.Contains("<>حذف‌شده"),
            "lane cancelled: summary sum excludes both status fields", sum);
        string count = SummaryFormula(plan, 1);
        Check((count.Contains("COUNTIFS") || count.Contains("SUMPRODUCT")) &&
              count.Contains("لغو") && count.Contains("حذف‌شده") &&
              count.Contains("IFERROR"),
            "lane cancelled: summary count excludes cancelled/deleted", count);
        string countif = SummaryFormula(plan, 2);
        Check(countif.Contains("<>حذف‌شده"),
            "lane cancelled: countif still excludes soft-deleted rows", countif);
        string sumifCancelled = SummaryFormula(plan, 3);
        Check(!sumifCancelled.Contains("<>لغو"),
            "lane cancelled: explicit لغو sumif is not self-excluding",
            sumifCancelled);
        string totalsFormula = plan.Stages
            .Where(s => s.Id.StartsWith("ds-totals-") &&
                s.Args["cells"] is JArray)
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>())
            .Select(c => (string)c["formula"] ?? "")
            .FirstOrDefault(f => f.Contains("SUM")) ?? "";
        Check(totalsFormula.Contains("<>حذف‌شده"),
            "lane cancelled: totals row excludes both status fields",
            totalsFormula == "" ? "no totals stage" : totalsFormula);
    }

    private static void AggregateAndAutoFrom()
    {
        // excludeField named but excludeValues omitted (weak model): the
        // cancelled values must be derived from that field's choices.
        var spec = Parse(
            "{\"title\":\"دیتابیس دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"total\":true," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1,\"excludeField\":\"status\"}]}}]," +
            "\"rows\":[{\"name\":\"برنج (نمونه)\",\"opening_stock\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}]," +
            "\"rows\":[{\"good\":\"برنج (نمونه)\",\"qty\":3,\"status\":\"لغو\"}]}]}",
            "lane aggregate: excludeField-only spec parses");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            string formula = StageLookup.CellFormula(plan, "stock",
                "db-aggregate-") ?? "";
            Check(formula.Contains("<>لغو") && formula.Contains("<>برگشتی"),
                "lane aggregate: exclusion derived when values omitted", formula);
            double value;
            Check(DatabaseCompiler.TryEvaluateFormula(spec, spec.Entity("goods"),
                      spec.Entity("goods").Field("stock"),
                      spec.Entity("goods").Rows[0], out value) && value == 10,
                "lane aggregate: evaluator also excludes لغو sale",
                value.ToString());
        }

        // autoFrom must match through the lookup that offers matchField, not
        // merely the first lookup to the same entity.
        var auto = Parse(
            "{\"title\":\"دیتابیس\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"code\",\"label\":\"کد جنس\",\"type\":\"text\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"price\",\"label\":\"قیمت (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"code\":\"G1\",\"name\":\"برنج (نمونه)\",\"price\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good_name\",\"label\":\"نام جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"good_code\",\"label\":\"کد جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"code\"}}," +
            "{\"key\":\"price\",\"label\":\"قیمت (افغانی)\",\"type\":\"money\"," +
            "\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"code\",\"valueField\":\"price\"}}]," +
            "\"rows\":[{\"good_name\":\"برنج (نمونه)\",\"good_code\":\"G1\"}]}]}",
            "lane autoFrom: two-lookup spec parses");
        if (auto != null)
        {
            string formula = DatabaseCompiler.FormulaFor(auto,
                auto.Entity("sales"), auto.Entity("sales").Field("price"), 5, 204);
            // good_code is column C (id=A, good_name=B, good_code=C).
            Check(formula.Contains("$C5"),
                "lane autoFrom: matches via the code lookup column", formula);
        }
    }

    private static void TemplateStatusAndGold()
    {
        var fuel = Load("fuel_station");
        if (fuel != null)
        {
            var daily = fuel.Entity("daily_sales").Field("status");
            Check(daily != null && daily.Choices.Contains("لغو") &&
                  daily.Choices.Contains("برگشتی"),
                "lane fuel: فروش روزانه has حالت لغو/برگشتی");
        }
        var clinic = Load("clinic");
        if (clinic != null)
        {
            var appt = clinic.Entity("appointments").Field("status");
            Check(appt != null && appt.Choices.Contains("لغو"),
                "lane clinic: نوبت‌ها has حالت لغو");
        }
        var payment = Parse(
            "{\"title\":\"دیتابیس\",\"language\":\"fa\",\"compose\":[\"customer\",\"payment\"]}",
            "lane payment: compose parses");
        if (payment != null)
        {
            var status = payment.Entity("payment").Field("status");
            Check(status != null && status.Choices.Contains("لغو"),
                "lane payment: حالت پرداخت can mark لغو",
                status == null ? "" : string.Join(",", status.Choices));
        }
        var gold = Load("gold_shop");
        if (gold != null)
        {
            var metric = gold.Summary.Metrics.FirstOrDefault(m =>
                m.Label.Contains("وزن خالص موجودی"));
            Check(metric != null && metric.Aggregate == "sumif" &&
                  metric.Criteria == "موجود" && metric.SumField == "net_weight",
                "lane gold: موجودی weight counts only موجود items",
                metric == null ? "missing" : metric.Aggregate + "/" + metric.Criteria);
            Check(!gold.Entity("items").Field("net_weight").Total,
                "lane gold: items totals row does not sum sold weight");
        }
    }

    private static void IntentAndForbidden()
    {
        _eq(null, AfghanIntent.Detect("دیتابیس بسته‌بندی بساز").Template,
            "lane intent: بسته‌بندی is not gov بست");
        _eq(null, AfghanIntent.Detect("مقدمه کتاب").Template,
            "lane intent: مقدمه is not قدم");
        _eq("gov_payroll", AfghanIntent.Detect("دیتابیس بست و قدم").Template,
            "lane intent: بست و قدم still gov");
        _eq("gold_shop", AfghanIntent.Detect("gold shops database").Template,
            "lane intent: English plural gold shops");
        string replacement;
        Check(AfghanIntent.ForbiddenTermIn("داروخانه‌ها", out replacement) != null,
            "lane forbidden: plural داروخانه‌ها flagged");
        Check(AfghanIntent.ForbiddenTermIn("رستورانت", out replacement) == null,
            "lane forbidden: رستورانت still clean");
        Check(AfghanIntent.ForbiddenTermIn("نوع بنزین", out replacement) != null &&
              replacement == "پطرول",
            "lane forbidden: بنزین alone -> پطرول", replacement);
        Check(AfghanIntent.ForbiddenTermIn("نام خانوادگی", out replacement) != null &&
              replacement == "تخلص",
            "lane forbidden: نام خانوادگی -> تخلص", replacement);
    }

    private static void SkillGateAndSlicing()
    {
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(LaneDatabaseTests).Assembly),
            new List<KeyValuePair<string, string>>());
        var dariReq = SkillGate.RequirementFor(packs, SkillHost.Excel,
            "build_database", "{\"template\":\"تانگ تیل\"}", "build it");
        Check(dariReq != null && dariReq.PreferredId == "afghan-business",
            "lane gate: Dari template name requires afghan-business",
            dariReq == null ? "null" : dariReq.PreferredId);
        var translitReq = SkillGate.RequirementFor(packs, SkillHost.Excel,
            "build_database", "{\"template\":\"tang_tel\"}", "build it");
        Check(translitReq != null && translitReq.PreferredId == "afghan-business",
            "lane gate: transliterated template requires afghan-business");

        // Composition slice: every selected digit + its NEVER rule + the
        // build instruction survive the 2600-char cap.
        string request = "دیتابیس کرایه موتر و هوتل و سفارش و ترمیم و فروش و خرید و قرض و حاضری و معاش دولتی و وارده و تحویلخانه";
        string slice = CompositionPrimitives.RenderSlice(request, true);
        Check(slice.Length <= 2600, "lane slice: composition within cap",
            slice.Length.ToString());
        Check(slice.Contains("build_database") && slice.Contains("compose"),
            "lane slice: build instruction survives cap");
        foreach (var p in CompositionPrimitives.Select(request))
            Check(slice.Contains(p.Id) && slice.Contains(p.Forbidden),
                "lane slice: digit + NEVER survives: " + p.Id);

        // Skill slice with huge checks/example: cap holds and the footer +
        // forbidden check are not truncated away.
        var pack = new SkillPack
        {
            Id = "test-pack", Version = "1.0", Host = SkillHost.Any,
            TitleEn = "Test", TitleFa = "آزمایش",
            Triggers = new string[0], TaskTypes = new string[0],
            Instructions = string.Join("\n", Enumerable.Range(1, 30)
                .Select(i => "Rule " + i + " " + new string('x', 120))),
            Checks = new[]
            {
                "FORBIDDEN: never do the wrong thing " + new string('y', 300),
                "Check totals " + new string('z', 300)
            },
            Examples = new[] { "Example " + new string('e', 900) }
        };
        string rendered = SkillGate.RenderSlice(pack, "test", false, 1200);
        Check(rendered.Length <= 1200, "lane slice: skill slice within cap",
            rendered.Length.ToString());
        Check(rendered.Contains("FORBIDDEN"),
            "lane slice: forbidden check survives cap");
        Check(rendered.Contains("Next: call the build tool"),
            "lane slice: footer survives cap", rendered.Substring(
                Math.Max(0, rendered.Length - 120)));
    }

    private static void GovCumulative()
    {
        var gov = Load("gov_payroll");
        if (gov != null)
        {
            var leave = gov.Entity("leave");
            Check(leave != null && leave.Field("remaining").IsAggregate,
                "lane gov: مانده رخصتی aggregates all leave rows");
        }
        var warehouse = Load("warehouse");
        if (warehouse != null)
        {
            var store = warehouse.Entity("warehouse_issue");
            Check(store != null && store.Field("remaining").IsAggregate,
                "lane gov: تحویلخانه موجودی aggregates movements per جنس");
            Check(store != null && !store.Field("remaining").Total &&
                  !store.Field("total_value").Total,
                "lane gov: warehouse موجودی not double-summed in totals");
        }
    }

    private static void CurrencyHeadingAndTemplateLanguage()
    {
        // Three currencies: heading naming only two mislabels the third.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"دیتابیس صرافی\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"payments\",\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی/دالر)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\",\"choices\":[\"افغانی\",\"دالر\",\"کلدار\"]}]," +
            "\"rows\":[{\"amount\":100,\"currency\":\"کلدار\"}]}]}", out errors);
        Check(spec == null && errors.Any(e => e.Contains("کلدار")),
            "lane currency: heading must name کلدار too",
            string.Join("; ", errors));

        var en = DatabaseTemplates.Load("fuel_station",
            new JObject { ["language"] = "en" }, out errors, TemplateReader);
        Check(en == null && errors.Any(e => e.Contains("fa")),
            "lane template: language en on Dari template is a precise error",
            string.Join("; ", errors));
    }
}
