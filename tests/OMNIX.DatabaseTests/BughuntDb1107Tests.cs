using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Database/formula lane 11:07 (base e819a2e): escaped-criteria length
// past Excel's 255 limit in cell-key branches, long excluded values in
// stock aggregates, distinct-count blank-row #DIV/0!, gold sample
// sold-but-موجود inconsistency, generic-word template veto.
internal static class BughuntDb1107Tests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        if (!ok && detail != null) Console.WriteLine("  detail: " + detail);
        _check(ok, name, detail);
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string> check)
    {
        _check = (ok, name, detail) => check(ok, name);
        DistinctCountBlankRows();
        EscapedKeyLength();
        LongExcludedValue();
        GoldSampleConsistency();
        GenericWordVeto();
        FoldedCurrencyAndStatus();
        MoneyLikeEscapes();
        AggregateSecondStatus();
        MetricCriteriaFold();
        AggregateKeyFamily();
        TotalOnId();
        ModelDefinedIdKey();
        IntDigitsAndNull();
        FoldedMoneyLabel();
        GovAndMobileIntent();
        TemplateDebtsAndUnits();
        ReviewFixes();
        FreshFixes();
    }

    private static void DistinctCountBlankRows()
    {
        // Capacity rows are blank: a blank row's numerator is 0 and its
        // MMULT denominator is 0 too (blank columns are excluded, text
        // columns do not equal blank), so 0/0 made the whole distinct
        // count #DIV/0! whenever the range held any blank row.
        string distinct = FormulaCatalog.DistinctCount("فروش", "B", 5, 204);
        Check(distinct.Contains("/(MMULT(") &&
              distinct.Contains("IFERROR(('فروش'!$B$5:$B$204=\"\"),1)"),
            "db1107 distinct: blank rows cannot divide 0/0", distinct);
        Check(FormulaCatalog.IsCompatibleWith(distinct, 15),
            "db1107 distinct: Office 2013 compatible");
    }

    private static void EscapedKeyLength()
    {
        // A 200-char key of '*' escapes to a 400-char criteria: Excel's
        // 255 limit applies to the escaped criteria string the MATCH /
        // SUMIFS actually receives, not the raw key length, so the
        // long-key branch must measure the escaped form.
        string lookup = FormulaCatalog.LookupValue("$C5", "اجناس", "B", "E", 5, 204);
        Check(lookup.Contains(
                  "AND(ISTEXT($C5),LEN(SUBSTITUTE(SUBSTITUTE(SUBSTITUTE($C5") &&
              lookup.Contains(">255)"),
            "db1107 lookup: branch measures escaped criteria length", lookup);
        Check(!lookup.Contains("LEN($C5)>255"),
            "db1107 lookup: raw-length branch gone", lookup);
        // Excel *IF(S) rejects criteria >255 chars with #VALUE!;
        // db0837: such literals take the chunked SUMPRODUCT twin
        // instead of being refused.
        Check(!Throws(() => FormulaCatalog.CountIf(
                "فروش", "B", 5, 204, new string('x', 256))),
            "bughunt-db1107: COUNTIF criteria over 255 twin");
        Check(!Throws(() => FormulaCatalog.SumIfs(
                "فروش", "F", 5, 204,
                new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>(
                        "B", new string('x', 256))
                })),
            "bughunt-db1107: SUMIFS criteria over 255 twin");
        Check(!Throws(() => FormulaCatalog.CountIf(
                "فروش", "B", 5, 204, new string('x', 255))),
            "bughunt-db1107: 255-char criteria still allowed");

        string formula = StockFormula("لغو");
        Check(formula.Contains("SUBSTITUTE($B5,\"*\",\"\")") &&
              formula.Contains(">255"),
            "db1107 stock: branch measures escaped criteria length", formula);
        Check(formula.Contains("SUMIFS(") && formula.Contains("SUMPRODUCT(IF(--("),
            "db1107 stock: both branches retained for short exclusions",
            formula);
    }

    private static void LongExcludedValue()
    {
        // Settled contract (db1637d26, DB3): excludeValues are
        // 1-255 chars — the parser refuses longer values and the
        // compiler mirrors that cap, so a raw 300-char value is a
        // clean named refusal, never a compile. (This test used to
        // mutate the spec past the parser and expect compilation;
        // that crashed the shard once the guard enforced its
        // message.) Within the cap, an excluded value whose
        // ESCAPED "<>..." criteria exceeds 255 (200 '*' escapes to
        // 402; a 255-char value makes "<>"+255=257) can never work
        // on the SUMIFS branch for any key, so the term must be
        // SUMPRODUCT-only.
        string refusal = null;
        try { StockFormula(new string('ل', 300)); }
        catch (ArgumentException ex) { refusal = ex.Message; }
        Check(refusal != null && refusal.Contains("excludeValues") &&
              refusal.Contains("255"),
            "db1107 stock: 300-char excludeValue refused cleanly",
            refusal);
        foreach (string excluded in new[]
                 { new string('ل', 255), new string('*', 200) })
        {
            string formula = StockFormula(excluded);
            Check(formula.Length > 0 && !formula.Contains("SUMIFS(") &&
                  !formula.Contains("COUNTIFS(") &&
                  formula.Contains("SUMPRODUCT(IF(--("),
                "db1107 stock: long excluded value leaves SUMIFS (" +
                excluded.Length + " chars)", formula);
            Check(FormulaCatalog.IsCompatibleWith(formula, 15),
                "db1107 stock: long-exclusion form Office 2013 compatible");
        }
    }

    private static string StockFormula(string excluded)
    {
        string json =
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"total\":true," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\"," +
            "\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\"," +
            "\"sign\":-1,\"excludeField\":\"status\",\"excludeValues\":[" +
            Newtonsoft.Json.JsonConvert.SerializeObject(
                excluded.Length > 80 ? "لغو" : excluded) + "]}]}}]," +
            "\"rows\":[{\"name\":\"برنج\",\"opening_stock\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"لغو\"]}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":3,\"status\":\"تکمیل\"}]}]}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, "db1107 stock spec parses (" +
            excluded.Length + ")", string.Join("; ", errors));
        if (spec == null) return "";
        if (excluded.Length > 80)
            spec.Entity("goods").Field("stock")
                .AggregateTerms[0].ExcludeValues = new[] { excluded };
        var plan = DatabaseCompiler.Compile(spec);
        var stage = plan.Stages.FirstOrDefault(
            s => s.Id == "db-aggregate-goods-stock");
        return stage != null ? (string)stage.Args["formula"] : "";
    }

    private static void GoldSampleConsistency()
    {
        // Sample sales sell انگشتر/دست‌بند نمونه تکمیل, so those items
        // cannot still be موجود: the موجود weight/count summary would
        // report sold gold as stock (27g/3 instead of شمش 10g/1).
        List<string> errors;
        var gold = DatabaseTemplates.Load("gold_shop", new JObject(),
            out errors);
        Check(gold != null, "db1107 gold loads", string.Join("; ", errors));
        if (gold == null) return;
        var sold = new HashSet<string>(gold.Entity("sales").Rows
            .Where(r => (string)r["status"] == "تکمیل")
            .Select(r => (string)r["item"]));
        foreach (var item in gold.Entity("items").Rows)
            if (sold.Contains((string)item["name"]))
                Check((string)item["status"] == "فروخته‌شده",
                    "db1107 gold: sold sample item is فروخته‌شده: " +
                    item["name"], (string)item["status"]);
        Check(gold.Entity("items").Rows.Any(
                r => (string)r["status"] == "موجود"),
            "db1107 gold: unsold sample item stays موجود");
    }

    private static void GenericWordVeto()
    {
        // «دکان»/«دوکان»/bare «معاش» are generic: alone they must not
        // veto a specific template the model chose from fuller context
        // (the length<4 guard never fired: دکان=4, دوکان=5, معاش=4).
        Check(AfghanIntent.TemplateMismatch(
                "برای دوکانم دیتابیس بساز", "grocery") == null,
            "db1107 intent: bare دوکان does not veto");
        Check(AfghanIntent.TemplateMismatch(
                "دکان بساز", "gold_shop") == null,
            "db1107 intent: bare دکان does not veto");
        Check(AfghanIntent.TemplateMismatch(
                "معاش بساز", "gov_payroll") == null,
            "db1107 intent: bare معاش does not veto gov payroll");
        // Specific words still veto.
        Check(AfghanIntent.TemplateMismatch(
                "تانگ تیل بساز", "shop") != null,
            "db1107 intent: specific تانگ تیل still vetoes");
        Check(AfghanIntent.TemplateMismatch(
                "خوراکه فروشی بساز", "shop") != null,
            "db1107 intent: specific خوراکه فروشی still vetoes");
    }

    private static void FoldedCurrencyAndStatus()
    {
        // Arabic ي (U+064A) spellings are canonicalised everywhere else
        // (FoldKey); accounting detection compared exactly, so
        // افغاني+دالر was not a currency field (AFN+USD summed) and
        // برگشتي / لغو شده rows entered every total.
        var entity = new DbEntity
        {
            Key = "sales",
            Fields = new List<DbField>
            {
                new DbField { Key = "currency", Label = "واحد پول",
                    Type = "choice",
                    Choices = new List<string> { "افغان\u064A", "دالر" } },
                new DbField { Key = "status", Label = "حالت فروش",
                    Type = "choice",
                    Choices = new List<string>
                        { "تکمیل", "برگشت\u064A", "لغو شده" } }
            }
        };
        Check(AccountingSemantics.CurrencyField(entity) != null,
            "db1107 fold: افغاني (Arabic ي) + دالر is a currency field");
        string[] excluded = AccountingSemantics.ExcludedValuesFor(
            entity.Fields[1]);
        Check(excluded.Length == 2,
            "db1107 fold: برگشتي and لغو شده are excluded values",
            string.Join(",", excluded));
    }

    private static void MoneyLikeEscapes()
    {
        // Explicit money stays money even when its label mentions a
        // percent discount; an aggregate balance over payments.amount
        // is money even though it has no {placeholder} formula.
        var entity = new DbEntity
        {
            Key = "customers",
            Fields = new List<DbField>
            {
                new DbField { Key = "amount", Type = "money", Total = true,
                    Label = "مبلغ با 10% تخفیف" },
                new DbField { Key = "balance", Type = "formula",
                    Total = true, Label = "باقی‌مانده",
                    AggregateSelfMatchField = "name",
                    AggregateTerms = new List<AggregateTerm>
                    {
                        new AggregateTerm { Entity = "payments",
                            MatchField = "customer",
                            ValueField = "amount", Sign = -1 }
                    } },
                new DbField { Key = "stock", Type = "formula",
                    Total = true, Label = "موجودی",
                    AggregateSelfMatchField = "name",
                    AggregateTerms = new List<AggregateTerm>
                    {
                        new AggregateTerm { Entity = "sales",
                            MatchField = "good",
                            ValueField = "qty", Sign = -1 }
                    } }
            }
        };
        Check(AccountingSemantics.IsMoneyLike(entity, entity.Fields[0]),
            "db1107 money: percent-labelled money is still money");
        Check(AccountingSemantics.IsMoneyLike(entity, entity.Fields[1]),
            "db1107 money: aggregate balance over amount is money");
        Check(!AccountingSemantics.IsMoneyLike(entity, entity.Fields[2]),
            "db1107 money: aggregate stock over qty is not money");
    }

    private static void AggregateSecondStatus()
    {
        // Soft-deleted (حذف‌شده) movement rows must leave stock too,
        // not only totals/summary: aggregate exclusions honoured just
        // the first status field.
        string json =
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"total\":true," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\"," +
            "\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\"," +
            "\"sign\":-1,\"excludeField\":\"status\",\"excludeValues\":[\"لغو\"]}]}}]," +
            "\"rows\":[{\"name\":\"برنج\",\"opening_stock\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"لغو\"]}," +
            "{\"key\":\"record_state\",\"label\":\"حالت ثبت\",\"type\":\"choice\"," +
            "\"choices\":[\"فعال\",\"حذف‌شده\"]}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":3,\"status\":\"تکمیل\"," +
            "\"record_state\":\"فعال\"}]}]}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, "db1107 second-status spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var stage = DatabaseCompiler.Compile(spec).Stages
            .FirstOrDefault(s => s.Id == "db-aggregate-goods-stock");
        string formula = stage != null ? (string)stage.Args["formula"] : "";
        Check(formula.Contains("<>\"لغو\"") &&
              formula.Contains("<>\"حذف‌شده\""),
            "db1107 stock: لغو and حذف‌شده both excluded", formula);
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static void MetricCriteriaFold()
    {
        // «لغو شده» (space) criteria vs «لغو‌شده» choice matched zero
        // rows in Excel and also re-added the <>لغو‌شده exclusion.
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"لغو‌شده\"]}]," +
            "\"rows\":[{\"amount\":5,\"status\":\"لغو‌شده\"}]}]," +
            "\"summary\":{\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"لغوها\",\"entity\":\"sales\",\"field\":\"status\"," +
            "\"criteria\":\"لغو شده\",\"aggregate\":\"countif\"}]}}",
            "db1107 metric criteria spec parses");
        if (spec == null) return;
        Check(spec.Summary.Metrics[0].Criteria == "لغو‌شده",
            "db1107 metric: criteria canonicalised to choice spelling",
            spec.Summary.Metrics[0].Criteria);
        var stage = DatabaseCompiler.Compile(spec).Stages
            .FirstOrDefault(st => st.Id == "db-summary");
        string text = stage == null ? "" : stage.Args.ToString();
        Check(text.Contains("لغو‌شده") && !text.Contains("<>لغو‌شده"),
            "db1107 metric: pinned لغو‌شده not also excluded", text);
    }

    private static void AggregateKeyFamily()
    {
        // selfMatch id (numeric sequence) vs movement lookup of names:
        // SUMIFS matched nothing, stock never moved, build passed.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\"," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"id\"," +
            "\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\"," +
            "\"valueField\":\"qty\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"name\":\"برنج\",\"opening_stock\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":3}]}]}", out errors);
        Check(bad == null && errors.Any(e => e.Contains("selfMatchField")),
            "db1107 aggregate: id-vs-name key mismatch rejected",
            string.Join("; ", errors));
    }

    private static void TotalOnId()
    {
        // total:true on id summed the filled-down sequence 1..capacity
        // against an expected 0: correct build failed its postcondition.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"کد\",\"type\":\"id\",\"total\":true}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"amount\":5}]}]}", out errors);
        Check(spec == null && errors.Any(e => e.Contains("total:true")),
            "db1107 total-id: total:true on id rejected, never summed",
            string.Join("; ", errors));
    }

    private static void ModelDefinedIdKey()
    {
        // Model's own text code column keyed "id": auto-insert added a
        // second id, stripped sample codes, duplicate-key rejection.
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"کد جنس\",\"type\":\"text\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]," +
            "\"rows\":[{\"id\":\"A-001\",\"name\":\"برنج\"}]}]}",
            "db1107 model-id spec parses");
        if (spec == null) return;
        var goods = spec.Entity("goods");
        Check(goods.Fields.Count(f => f.Key == "id") == 1 &&
              (string)goods.Rows[0]["id"] == "A-001",
            "db1107 model-id: one id column, sample code preserved");
    }

    private static void IntDigitsAndNull()
    {
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"capacity\":\"٢٠٠\"," +
            "\"entities\":[{\"key\":\"goods\",\"sheet\":\"اجناس\"," +
            "\"title\":\"اجناس\",\"fields\":[{\"key\":\"name\"," +
            "\"label\":\"نام\",\"type\":\"text\"}],\"rows\":[]}]}",
            "db1107 int: Arabic-Indic capacity parses");
        if (spec != null)
            Check(spec.Capacity == 200, "db1107 int: ٢٠٠ == 200",
                spec.Capacity.ToString());
        var nullCap = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"capacity\":null," +
            "\"entities\":[{\"key\":\"goods\",\"sheet\":\"اجناس\"," +
            "\"title\":\"اجناس\",\"fields\":[{\"key\":\"name\"," +
            "\"label\":\"نام\",\"type\":\"text\"}],\"rows\":[]}]}",
            "db1107 int: null capacity is omitted");
        if (nullCap != null)
            Check(nullCap.Capacity == 200,
                "db1107 int: null capacity defaults", 
                nullCap.Capacity.ToString());
    }

    private static void FoldedMoneyLabel()
    {
        // «مبلغ (افغاني)» Arabic ي, type number: money detection was
        // exact, so mixed-currency totals summed AFN+USD together.
        var field = new DbField { Key = "amount", Type = "number",
            Total = true, Label = "مبلغ (افغان\u064A)" };
        Check(AccountingSemantics.IsMoneyLike(field),
            "db1107 fold: افغاني-labelled number is money");
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]}]}",
            "db1107 fold: probe spec parses");
        if (spec != null)
            Check(DesignSystem.MoneyFormatForCurrency(spec,
                    "افغان\u064A") != null,
                "db1107 fold: افغاني wears AFN format");
    }

    private static void GovAndMobileIntent()
    {
        Check(AfghanIntent.TemplateMismatch(
                "لیست معاشات دولتی بساز", "gov_payroll") == null,
            "db1107 intent: معاشات دولتی is gov payroll");
        Check(AfghanIntent.TemplateMismatch(
                "حاضری دولتی بساز", "gov_payroll") == null,
            "db1107 intent: حاضری دولتی is gov payroll");
        Check(AfghanIntent.TemplateMismatch(
                "حاضری کارمندان بساز، نمبر موبایل هم داشته باشد",
                "attendance_payroll") == null,
            "db1107 intent: bare موبایل field mention does not veto");
        Check(AfghanIntent.TemplateMismatch(
                "موبایل فروشی بساز", "shop") != null,
            "db1107 intent: موبایل فروشی still vetoes");
    }

    private static void TemplateDebtsAndUnits()
    {
        foreach (string kind in new[]
                 { "fuel_station", "gold_shop", "grocery", "pharmacy",
                   "mobile_shop", "restaurant" })
        {
            List<string> errors;
            var spec = DatabaseTemplates.Load(kind, new JObject(),
                out errors);
            Check(spec != null, "db1107 template loads: " + kind,
                string.Join("; ", errors));
            if (spec == null) continue;
            // Opening debts must reach the summary wherever the
            // entity carries them (قرض قبلی + فروش = باقی‌مانده).
            foreach (var entity in spec.Entities)
                foreach (string debt in new[]
                         { "previous_debt", "our_debt" })
                    if (entity.Field(debt) != null)
                        Check(spec.Summary.Metrics.Any(m =>
                                m.Entity == entity.Key &&
                                m.Field == debt),
                            "db1107 template " + kind + ": summary has " +
                            entity.Key + "." + debt);
        }
        List<string> fuelErrors;
        var fuel = DatabaseTemplates.Load("fuel_station", new JObject(),
            out fuelErrors);
        if (fuel != null)
        {
            Check(!fuel.Summary.Metrics.Any(m =>
                    m.Entity == "tanks" && m.Aggregate == "sum"),
                "db1107 fuel: no mixed لیتر+کیلو tank total");
            Check(fuel.Summary.Metrics.Count(m =>
                    m.Entity == "tanks" && m.Criteria == "لیتر") == 2 &&
                  fuel.Summary.Metrics.Count(m =>
                    m.Entity == "tanks" && m.Criteria == "کیلو") == 2,
                "db1107 fuel: tank stock/variance split by unit");
        }
        List<string> groceryErrors;
        var grocery = DatabaseTemplates.Load("grocery", new JObject(),
            out groceryErrors);
        if (grocery != null)
            foreach (string entityKey in new[] { "sales", "purchases" })
            {
                var unit = grocery.Entity(entityKey).Field("unit");
                Check(unit != null && unit.AutoFromEntity == "goods",
                    "db1107 grocery: " + entityKey +
                    " unit pulled from goods unit");
            }
    }

    private static void ReviewFixes()
    {
        // Aggregate money by real target type, not name tokens:
        // total_qty stock is not money; money-typed received is.
        var manual = new DatabaseSpec();
        var cust = new DbEntity { Key = "customers", Fields =
            new List<DbField>
            {
                new DbField { Key = "name", Type = "text", Label = "نام" },
                new DbField { Key = "stock", Type = "formula",
                    Label = "موجودی", AggregateSelfMatchField = "name",
                    AggregateTerms = new List<AggregateTerm>
                    { new AggregateTerm { Entity = "sales",
                        MatchField = "customer",
                        ValueField = "total_qty", Sign = -1 } } },
                new DbField { Key = "balance", Type = "formula",
                    Label = "باقی‌مانده", AggregateSelfMatchField = "name",
                    AggregateTerms = new List<AggregateTerm>
                    { new AggregateTerm { Entity = "payments",
                        MatchField = "customer",
                        ValueField = "received", Sign = -1 } } }
            } };
        manual.Entities.Add(cust);
        manual.Entities.Add(new DbEntity { Key = "sales", Fields =
            new List<DbField>
            { new DbField { Key = "total_qty", Type = "number",
                Label = "مقدار" } } });
        manual.Entities.Add(new DbEntity { Key = "payments", Fields =
            new List<DbField>
            { new DbField { Key = "received", Type = "money",
                Label = "دریافت" } } });
        AccountingSemantics.ResolveAggregateMoney(manual);
        Check(!AccountingSemantics.IsMoneyLike(cust, cust.Fields[1]),
            "db1107 review: aggregate over total_qty is not money");
        Check(AccountingSemantics.IsMoneyLike(cust, cust.Fields[2]),
            "db1107 review: aggregate over money received is money");
        Check(!FormulaCatalog.ExcludedValueTooLong(new string('x', 253)) &&
              FormulaCatalog.ExcludedValueTooLong(new string('x', 254)),
            "db1107 review: excluded criteria 255 boundary exact");

        // Percent-labelled currency number/formula stays money;
        // a true percent ratio does not.
        var pctEntity = new DbEntity { Key = "sales", Fields =
            new List<DbField>
            {
                new DbField { Key = "amount", Type = "number",
                    Label = "مبلغ (افغان\u064A) با 10% تخفیف" },
                new DbField { Key = "net", Type = "formula",
                    Label = "مبلغ بعد از 10% تخفیف",
                    Formula = "{amount}" },
                new DbField { Key = "share", Type = "formula",
                    Label = "فیصدی سود", Formula = "{amount}/{amount}" }
            } };
        Check(AccountingSemantics.IsMoneyLike(pctEntity,
                pctEntity.Fields[0]),
            "db1107 review: percent currency number is money");
        Check(AccountingSemantics.IsMoneyLike(pctEntity,
                pctEntity.Fields[1]),
            "db1107 review: percent discount formula is money");
        Check(!AccountingSemantics.IsMoneyLike(pctEntity,
                pctEntity.Fields[2]),
            "db1107 review: percent ratio is not money");

        // Currency field by choices alone (unit / نوع پول, دالر امریکایی).
        var unitEntity = new DbEntity { Key = "sales", Fields =
            new List<DbField>
            { new DbField { Key = "unit", Label = "نوع پول",
                Type = "choice",
                Choices = new List<string>
                    { "افغانی", "دالر امریکایی" } } } };
        Check(AccountingSemantics.CurrencyField(unitEntity) != null,
            "db1107 review: currency choices detect without label gate");
        var statusEntity = new DbEntity { Key = "sales", Fields =
            new List<DbField>
            { new DbField { Key = "status", Label = "حالت",
                Type = "choice",
                Choices = new List<string> { "تکمیل", "رد‌شده" } } } };
        Check(AccountingSemantics.ExcludedValuesFor(
                statusEntity.Fields[0]).Length == 1,
            "db1107 review: رد‌شده rows are excluded");

        // Mixed-currency heading, folded both ways.
        List<string> errors;
        var badHead = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغان\u064A)\",\"type\":\"money\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}],\"rows\":[]}]}", out errors);
        Check(badHead == null,
            "db1107 review: افغاني-only heading in mixed sheet rejected",
            string.Join("; ", errors));
        var codeHead = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ (AFN/USD)\",\"type\":\"money\"}," +
            "{\"key\":\"currency\",\"label\":\"نوع پول\",\"type\":\"choice\"," +
            "\"choices\":[\"AFN\",\"USD $\"]}],\"rows\":[]}]}",
            "db1107 review: AFN/USD heading over code choices accepted");
        var goodHead = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغان\u064A/دالر)\",\"type\":\"money\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}],\"rows\":[]}]}",
            "db1107 review: افغاني/دالر heading accepted");

        // Auto-id label must not collide with a model کد column;
        // numeric model id with total:true is never summed.
        var codeSpec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"code\",\"label\":\"کد\",\"type\":\"text\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]," +
            "\"rows\":[{\"code\":\"A1\",\"name\":\"برنج\"}]}]}",
            "db1107 review: model کد column spec parses");
        if (codeSpec != null)
        {
            var labels = codeSpec.Entity("goods").Fields
                .Select(f => f.Label).ToList();
            Check(labels.Distinct().Count() == labels.Count,
                "db1107 review: auto-id heading does not duplicate کد",
                string.Join(",", labels));
        }
        var numId = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"کد\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"id\":7,\"amount\":5}]}]}",
            "db1107 review: numeric model id spec parses");
        if (numId != null)
            Check(!numId.Summary.Metrics.Any(m => m.Field == "id" ||
                    m.SumField == "id"),
                "db1107 review: numeric id never auto-summed");

        // Gregorian date (serial) vs jalali-date (text) aggregate keys.
        var badKey = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"days\",\"sheet\":\"روزها\",\"title\":\"روزها\",\"fields\":[" +
            "{\"key\":\"day\",\"label\":\"روز\",\"type\":\"date\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"day\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"day\",\"valueField\":\"qty\",\"sign\":1}]}}]," +
            "\"rows\":[{\"day\":\"2024-01-01\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"day\",\"label\":\"روز\",\"type\":\"jalali-date\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"day\":\"1403/07/15\",\"qty\":3}]}]}", out errors);
        Check(badKey == null && errors.Any(e =>
                e.Contains("selfMatchField")),
            "db1107 review: date-vs-jalali aggregate key rejected",
            string.Join("; ", errors));

        // Text-field metric criteria canonicalised to sample spelling;
        // Arabic-kaf کلدار sample amount coerces.
        var textCrit = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"state\",\"label\":\"حالت\",\"type\":\"text\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"state\":\"لغو‌شده\",\"amount\":\"۱۲۵۰ \u0643لدار\"}]}]," +
            "\"summary\":{\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"لغوها\",\"entity\":\"sales\",\"field\":\"state\"," +
            "\"criteria\":\"لغو شده\",\"aggregate\":\"countif\"}]}}",
            "db1107 review: text criteria + كلدار amount spec parses");
        if (textCrit != null)
        {
            Check(textCrit.Summary.Metrics[0].Criteria == "لغو‌شده",
                "db1107 review: text criteria canonicalised to sample",
                textCrit.Summary.Metrics[0].Criteria);
            Check(Convert.ToDouble(textCrit.Entity("sales")
                    .Rows[0]["amount"]) == 1250,
                "db1107 review: ۱۲۵۰ كلدار coerces to 1250");
        }
    }

    private static void FreshFixes()
    {
        List<string> errors;
        // Formula-looking labels/choices/metric labels fail at parse,
        // not mid-build after earlier sheets exist.
        var badLabel = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"=مبلغ\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[]}]}", out errors);
        Check(badLabel == null,
            "db1107 fresh: = label rejected at parse",
            string.Join("; ", errors));
        var badMetric = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}],\"rows\":[]}]," +
            "\"summary\":{\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"=SUM(A1)\",\"entity\":\"sales\",\"aggregate\":\"count\"}]}}",
            out errors);
        Check(badMetric == null,
            "db1107 fresh: = metric label rejected at parse",
            string.Join("; ", errors));
        // Cell-reference sheet names Excel refuses.
        // Excel allows cell-reference-looking sheet names (Q1,
        // FY2024); the compiler always quotes sheet refs.
        Check(DatabaseSpecParser.IsValidSheetName("Q1") &&
              DatabaseSpecParser.IsValidSheetName("فروش"),
            "db1107 fresh: Q1 sheet name allowed (quoted in formulas)");
        // Empty/oversized excludeValues.
        string StockWithExclude(string values)
        {
            return "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\"," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\"," +
            "\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\"," +
            "\"sign\":-1,\"excludeField\":\"status\",\"excludeValues\":" + values +
            "}]}}],\"rows\":[{\"name\":\"برنج\",\"opening_stock\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"لغو\"]}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":3,\"status\":\"تکمیل\"}]}]}";
        }
        Check(DatabaseSpecParser.Parse(StockWithExclude("[\"\"]"),
                out errors) == null,
            "db1107 fresh: empty excludeValue rejected",
            string.Join("; ", errors));
        Check(DatabaseSpecParser.Parse(
                StockWithExclude("[\"" + new string('x', 900) + "\"]"),
                out errors) == null,
            "db1107 fresh: oversized excludeValue rejected",
            string.Join("; ", errors));
        // Money division by constant rounds; ratio does not;
        // typed AFN sample money rounds whole.
        var shareEntity = new DbEntity { Key = "sales", Fields =
            new List<DbField>
            {
                new DbField { Key = "total", Type = "money",
                    Label = "مجموع (افغانی)" },
                new DbField { Key = "share", Type = "formula",
                    Label = "سهم (افغانی)", Formula = "{total}/3" },
                new DbField { Key = "ratio", Type = "formula",
                    Label = "فیصدی سود", Formula = "{total}/{total}" }
            } };
        Check(AccountingSemantics.MoneyDecimals(
                shareEntity, shareEntity.Fields[1]) == 0,
            "db1107 fresh: money share /3 rounds whole AFN");
        Check(AccountingSemantics.MoneyDecimals(
                shareEntity, shareEntity.Fields[2]) == null,
            "db1107 fresh: percent ratio not rounded");
        var typed = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"paid\",\"label\":\"پرداخت‌شده (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"paid\":100.5}]}]}",
            "db1107 fresh: typed money spec parses");
        if (typed != null)
            Check(Convert.ToDouble(typed.Entity("sales")
                    .Rows[0]["paid"]) == 100.5,
                "db1107 fresh: typed sample money preserved as sent");
        // Mixed-unit template totals gone.
        foreach (string kind in new[] { "grocery", "pharmacy",
                                        "restaurant" })
        {
            var spec = DatabaseTemplates.Load(kind, new JObject(),
                out errors);
            Check(spec != null, "db1107 fresh template loads: " + kind,
                string.Join("; ", errors));
            if (spec == null) continue;
            bool mixedTotal = spec.Entities.Any(e =>
                e.Field("unit") != null &&
                e.Fields.Any(f => f.Total &&
                    (f.Key == "stock" || f.Key == "qty")));
            Check(!mixedTotal,
                "db1107 fresh: " + kind +
                " no mixed-unit stock/qty total");
            if (kind == "pharmacy")
                Check(!spec.Summary.Metrics.Any(m =>
                        m.Entity == "medicines" &&
                        m.Aggregate == "sum" && m.Field == "stock") &&
                    spec.Summary.Metrics.Count(m =>
                        m.Entity == "medicines" &&
                        m.Aggregate == "sumif") == 4,
                    "db1107 fresh: pharmacy stock summary split by unit");
        }
        // Oversized compose capped before materialising.
        string compose = "{\"title\":\"دکان\",\"language\":\"fa\"," +
            "\"compose\":[" + string.Join(",",
                Enumerable.Repeat("\"customer\"", 5000)) + "]}";
        Check(DatabaseSpecParser.Parse(compose, out errors) == null &&
              errors.Any(e => e.Contains("compose has")),
            "db1107 fresh: oversized compose capped",
            string.Join("; ", errors.Take(2)));
    }
}
