using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Bug-hunt 19:07 DATABASE/WORD/PPT lane (20 confirmed + 6 suspected,
// summaries only) plus remaining 18:37 database/Word/PPT groups not
// fixed in a086dab. Pure-logic behaviour where reachable; COM-only
// paths (real Word/PowerPoint/Excel) are source contracts, labelled
// as such — real Office remains unproven here.
public static class Bughunt1907DbTests
{
    private static string ReadSource(string relative)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string path = Path.Combine(dir, relative);
            if (File.Exists(path)) return File.ReadAllText(path);
            dir = Path.GetDirectoryName(dir);
        }
        return "";
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch { return true; }
    }

    private static DatabaseSpec Parse(string json, out List<string> errors)
    {
        return DatabaseSpecParser.Parse(json, out errors);
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- D3 sample-number coercion: no silent amount change ----
        double amount;
        check(!DatabaseSpecParser.TryCoerceSampleNumber(
                  "$1 2,3 AFN", out amount),
            "1907db coerce: two currency units refused, not 123");
        check(!DatabaseSpecParser.TryCoerceSampleNumber("1,2,3", out amount) &&
              !DatabaseSpecParser.TryCoerceSampleNumber("12,34", out amount) &&
              !DatabaseSpecParser.TryCoerceSampleNumber("1 2", out amount),
            "1907db coerce: ambiguous separator grouping refused");
        check(DatabaseSpecParser.TryCoerceSampleNumber("1,250 افغانی", out amount) &&
              amount == 1250 &&
              DatabaseSpecParser.TryCoerceSampleNumber("$12.50", out amount) &&
              amount == 12.50 &&
              DatabaseSpecParser.TryCoerceSampleNumber("1 250.5", out amount) &&
              amount == 1250.5,
            "1907db coerce: grouped/single-unit amounts still coerce");

        // ---- D9 percent convention ----
        List<string> errors;
        var percentSpec = Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"discount_percent\",\"label\":\"Discount %\",\"type\":\"number\"}]," +
            "\"rows\":[{\"name\":\"a\",\"discount_percent\":10}," +
            "{\"name\":\"b\",\"discount_percent\":\"25%\"}," +
            "{\"name\":\"c\",\"discount_percent\":0.5}]}]}", out errors);
        check(percentSpec != null &&
              Math.Abs(Convert.ToDouble(
                  percentSpec.Entities[0].Rows[0]["discount_percent"]) - 0.10) < 1e-9 &&
              Math.Abs(Convert.ToDouble(
                  percentSpec.Entities[0].Rows[1]["discount_percent"]) - 0.25) < 1e-9 &&
              Math.Abs(Convert.ToDouble(
                  percentSpec.Entities[0].Rows[2]["discount_percent"]) - 0.5) < 1e-9,
            "1907db percent: 10 / 25% / 0.5 all store as fractions");

        // ---- D10 constant /0, D11 duplicate aggregate, D5 key types ----
        var divZero = Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"e\",\"sheet\":\"S\",\"title\":\"S\",\"fields\":[" +
            "{\"key\":\"fee\",\"label\":\"Fee\",\"type\":\"money\"}," +
            "{\"key\":\"share\",\"label\":\"Share\",\"type\":\"formula\",\"formula\":\"{fee}/(2-2)\"}]," +
            "\"rows\":[{\"fee\":100}]}]}", out errors);
        check(divZero == null && errors.Any(e => e.Contains("constant zero")),
            "1907db formula: constant zero divisor refused with repair hint");
        var divField = Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"e\",\"sheet\":\"S\",\"title\":\"S\",\"fields\":[" +
            "{\"key\":\"fee\",\"label\":\"Fee\",\"type\":\"money\"}," +
            "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}," +
            "{\"key\":\"unit\",\"label\":\"Unit\",\"type\":\"formula\",\"formula\":\"{fee}/{qty}\"}],\"rows\":[{\"fee\":100,\"qty\":2}]}]}",
            out errors);
        check(divField != null,
            "1907db formula: division by a field stays legal");

        string aggregateJson =
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"Goods\",\"title\":\"Goods\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"stock\",\"label\":\"Stock\",\"type\":\"formula\",\"aggregate\":{\"selfMatchField\":\"name\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}," +
            "{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"name\":\"rice\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"Good\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}]," +
            "\"rows\":[{\"good\":\"rice\",\"qty\":1}]}]}";
        var dupAggregate = Parse(aggregateJson, out errors);
        check(dupAggregate == null &&
              errors.Any(e => e.Contains("duplicate aggregate term")),
            "1907db aggregate: duplicate term refused (double-count)");

        var badLookup = Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"Goods\",\"title\":\"Goods\",\"fields\":[" +
            "{\"key\":\"code\",\"label\":\"Code\",\"type\":\"number\"}," +
            "{\"key\":\"price\",\"label\":\"Price\",\"type\":\"money\"}],\"rows\":[{\"code\":7,\"price\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"Good\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"code\"}}," +
            "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}],\"rows\":[{\"good\":\"7\",\"qty\":1}]}]}",
            out errors);
        check(badLookup == null &&
              errors.Any(e => e.Contains("lookup key must be")),
            "1907db lookup: numeric target key refused");

        // ---- E2 NumberToWords rounding across 10^15 ----
        check(Throws(() => NumberToWords.Money(
                  999999999999999.995m, false, "dollars", "cents")),
            "1837db words: rounding to 10^15 throws cleanly, no IndexOutOfRange");
        check(NumberToWords.Money(999999999999999m, false, "dollars", "cents")
                  .Contains("trillion"),
            "1837db words: just below the bound still spells");

        // ---- E1 aggregate money chain deeper than 4 ----
        var chain = new DatabaseSpec { Language = "en", Title = "T" };
        var payments = new DbEntity { Key = "payments", Sheet = "P", Title = "P" };
        payments.Fields.Add(new DbField { Key = "name", Label = "Name", Type = "text" });
        payments.Fields.Add(new DbField { Key = "amount", Label = "Amount", Type = "money" });
        chain.Entities.Add(payments);
        string previousEntity = "payments", previousField = "amount";
        for (int i = 1; i <= 7; i++)
        {
            var entity = new DbEntity
            { Key = "level" + i, Sheet = "L" + i, Title = "L" + i };
            entity.Fields.Add(new DbField { Key = "name", Label = "Name", Type = "text" });
            entity.Fields.Add(new DbField
            {
                Key = "balance", Label = "Balance", Type = "formula",
                AggregateSelfMatchField = "name",
                AggregateTerms = new List<AggregateTerm>
                {
                    new AggregateTerm
                    {
                        Entity = previousEntity, MatchField = "name",
                        ValueField = previousField, Sign = 1
                    }
                }
            });
            chain.Entities.Add(entity);
            previousEntity = "level" + i;
            previousField = "balance";
        }
        AccountingSemantics.ResolveAggregateMoney(chain);
        var deepest = chain.Entities[7].Fields[1];
        check(deepest.AggregateTerms[0].ValueIsMoney == true &&
              AccountingSemantics.IsMoneyLike(chain.Entities[7], deepest),
            "1837db aggregate: money chain 7 deep resolves (no 4-pass cap)");

        // ---- D1/D2/D8 compiler: validation, count, average ----
        var spec = new DatabaseSpec
        {
            Language = "en", Title = "Shop", Capacity = 50,
            Summary = new DbSummary
            {
                Sheet = "Summary", Title = "Summary",
                Metrics = new List<DbMetric>
                {
                    new DbMetric { Label = "Records", Entity = "sales", Aggregate = "count" },
                    new DbMetric { Label = "Average amount", Entity = "sales", Field = "amount", Aggregate = "average" }
                }
            }
        };
        var sales = new DbEntity { Key = "sales", Sheet = "Sales", Title = "Sales" };
        sales.Fields.Add(new DbField { Key = "customer", Label = "Customer", Type = "text", Required = true });
        sales.Fields.Add(new DbField { Key = "amount", Label = "Amount", Type = "money", Required = true });
        sales.Fields.Add(new DbField { Key = "when", Label = "Date", Type = "date" });
        sales.Fields.Add(new DbField { Key = "jalali", Label = "Jalali", Type = "jalali-date" });
        sales.Fields.Add(new DbField { Key = "phone", Label = "Phone", Type = "phone" });
        sales.Fields.Add(new DbField
        {
            Key = "status", Label = "Status", Type = "choice",
            Choices = new List<string> { "done", "cancelled" }
        });
        sales.Rows.Add(JObject.Parse(
            "{\"customer\":\"Ahmad\",\"amount\":100,\"status\":\"done\"}"));
        spec.Entities.Add(sales);
        var plan = DatabaseCompiler.Compile(spec);
        Func<string, CompiledStage> stage = id =>
            plan.Stages.FirstOrDefault(s => s.Id == id);
        var amountValidation = StageLookup.ValidationItem(plan, spec, "sales", "amount");
        check(amountValidation != null &&
              (string)amountValidation["capability"] == "validation.decimal" &&
              (bool)amountValidation["ignoreBlank"] == false,
            "1907db validation: required money gets decimal validation, blank refused");
        var customerValidation = StageLookup.ValidationItem(plan, spec, "sales", "customer");
        check(customerValidation != null &&
              (string)customerValidation["capability"] == "validation.text_length" &&
              (bool)customerValidation["ignoreBlank"] == false,
            "1907db validation: required text gets text-length validation");
        check(StageLookup.ValidationItem(plan, spec, "sales", "when") != null &&
              (string)StageLookup.ValidationItem(plan, spec, "sales", "when")["capability"] == "validation.date" &&
              StageLookup.ValidationItem(plan, spec, "sales", "jalali") != null &&
              ((string)StageLookup.ValidationItem(plan, spec, "sales", "jalali")["formula"]).Contains("TEXT(") &&
              StageLookup.ValidationItem(plan, spec, "sales", "phone") != null,
            "1907db validation: date/jalali/phone columns validated");
        var summary = stage("db-summary");
        string summaryJson = summary.Args.ToString();
        check(summaryJson.Contains("SUMPRODUCT(--(") &&
              summaryJson.Contains("ISBLANK(") &&
              summaryJson.Contains("cancelled"),
            "1907db count: rows counted by any typed field, cancelled excluded");
        check(summaryJson.Contains("#,##0.00"),
            "1907db average: two decimals, not hidden by whole-unit format");

        // ---- D4 literal criteria SUMPRODUCT semantics ----
        // FormulaCatalog criteria are literal text (db0807/
        // db2307): "100" matches text "100" only in the twin;
        // typed numeric summary criteria take the compiler's
        // ISNUMBER form instead. Exclusion is Exclude(v).
        string longText = new string('x', 300);
        string countIfs = FormulaCatalog.CountIfs("S", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("A", "100"),
                new KeyValuePair<string, string>("B", longText)
            });
        check(countIfs.Contains("SUMPRODUCT(") &&
              countIfs.Contains("=\"100\"") &&
              !countIfs.Contains("ISNUMBER('S'!$A$5:$A$204)"),
            "1907db criteria: numeric-looking criteria stays literal in SUMPRODUCT form");
        string excluded = FormulaCatalog.CountIfs("S", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("A",
                    FormulaCatalog.Exclude("0")),
                new KeyValuePair<string, string>("B", longText)
            });
        check(excluded.Contains("'S'!$A$5:$A$204<>\"0\""),
            "1907db criteria: exclusion is the exact complement (blanks kept)");

        // ---- D12 create_data_table bidi / hiding formats ----
        check(Throws(() => ExcelTablePlanValidator.ValidatePlan(
                  "{\"sheet\":\"S\",\"headers\":[\"A\"],\"rows\":[[{\"formula\":\"=1\",\"numberFormat\":\";;;\"}]]}")),
            "1907db table: hiding numberFormat ;;; refused");
        check(Throws(() => ExcelTablePlanValidator.ValidatePlan(
                  "{\"sheet\":\"S\",\"headers\":[\"A\"],\"rows\":[[{\"formula\":\"=1\",\"numberFormat\":\"0;;\"}]]}")),
            "1907db table: empty format section refused");
        check(Throws(() => ExcelTablePlanValidator.ValidatePlan(
                  "{\"sheet\":\"S\",\"headers\":[\"A\\u202E\"],\"rows\":[[1]]}")),
            "1907db table: bidi override in header refused");
        check(!Throws(() => ExcelTablePlanValidator.ValidatePlan(
                  "{\"sheet\":\"S\",\"headers\":[\"Amount\"],\"rows\":[[{\"formula\":\"=1\",\"numberFormat\":\"#,##0\\\" AFN\\\";[Red](#,##0\\\" AFN\\\")\"}]]}")),
            "1907db table: visible money format still allowed");

        // ---- D13 Word template dates/times ----
        check(Throws(() => WordLane.PlanLetter(JObject.Parse(
                  "{\"subject\":\"x\",\"body\":\"y\",\"date\":\"1404/13/40\"}"))),
            "1907word template: impossible Jalali date refused");
        check(Throws(() => WordLane.PlanLetter(JObject.Parse(
                  "{\"language\":\"en\",\"subject\":\"x\",\"body\":\"y\",\"date\":\"2026-02-30\"}"))),
            "1907word template: impossible Gregorian date refused");
        check(Throws(() => WordLane.PlanMinutes(JObject.Parse(
                  "{\"agenda\":[\"x\"],\"time\":\"25:99\"}"))),
            "1907word template: impossible meeting time refused");
        check(!Throws(() => WordLane.PlanMinutes(JObject.Parse(
                  "{\"agenda\":[\"x\"],\"date\":\"1404/09/30\",\"time\":\"۹:۰۰\"}"))),
            "1907word template: real Jalali date + Persian-digit time accepted");

        // ---- D15 style quantise ----
        check(Throws(() => WordLane.ValidateStyleChanges(
                  JObject.Parse("{\"fontSize\":11.3}"))),
            "1907word style: non-0.5pt font size refused before mutation");
        check(!Throws(() => WordLane.ValidateStyleChanges(
                  JObject.Parse("{\"fontSize\":11.5}"))),
            "1907word style: 0.5pt font size accepted");

        // ---- E7 fa chart.title preview ----
        string ppt = ReadSource(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        check(ppt.Contains("عنوان نمودار") &&
              !ppt.Contains("\" / شمارهٔ اسلاید \" + SlideArg(a) +\n                        \" تنظیم می‌شود.\""),
            "1837ppt preview: fa chart.title says chart title, not slide number");

        // ---- COM-only source contracts (real Office unproven) ----
        string wordEngine = ReadSource(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string wordLaneCom = ReadSource(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        string extensions = ReadSource(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        check(wordEngine.Contains("OfficeCapabilityWordLane.RequireWritable(doc)") &&
              extensions.Contains("OfficeCapabilityWordLane.RequireWritable(doc)") &&
              wordLaneCom.Contains("public static void RequireWritable"),
            "1907word writable: precheck on engine/extensions/lane paths (contract)");
        check(wordEngine.Contains("WordReview.AppliedHeaderFooterText") &&
              extensions.Contains("WordReview.AppliedHeaderFooterText"),
            "1837word header/footer: primary + first-page text cleaned (contract)");
        check(extensions.Contains("refusing an ambiguous delete") &&
              wordLaneCom.Contains("refusing to write a value outside the list"),
            "1837/1907word content control: ambiguous delete + dropdown outside list refused (contract)");
        check(wordEngine.Contains("alignment must be left, center, right or justify") &&
              extensions.Contains("case must be upper, lower, title or sentence"),
            "1837word enums: invalid values refused, not defaulted (contract)");
        check(ppt.Contains("ResolveShapeChecked") &&
              ppt.Contains("is ambiguous: index") &&
              wordEngine.Contains("ValidatePowerPointTarget"),
            "1907/1837ppt preview: target existence/type/ambiguity + numeric shape name (contract)");
        check(ppt.Contains("RequireNoDuplicateAnimation") &&
              ppt.Contains("zero-duration") &&
              extensions.Contains("zero-duration"),
            "1907ppt durations/duplicates: zero refused, duplicate animation refused (contract)");
        check(ppt.Contains("previous height was restored") &&
              ppt.Contains("redistributed column"),
            "1907ppt row-height/column-width: exact verify with rollback (contract)");
        check(ppt.Contains("oldTransitions") &&
              ppt.Contains("added.Delete()"),
            "1907ppt apply: verify failure rolls back transition/animation (contract)");
    }
}
