using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

// Bug hunt 2026-12-23 21:07 (database/Word/PPT lane): 20:37 backlog
// (SUMPRODUCT error poisoning, mixed-unit composition totals, sum
// over id/cumulative balance, multi-year leave, per-IMEI stock,
// live Jalali validation, 1-trillion cap) + new finds (expanded
// register totals, warehouse unit merge, leave days/type, Word/PPT
// enum/null/validate-before-mutate/shape-resolver guards).
// COM apply paths are source-pinned; compiler/formula logic is
// exercised directly. Real Excel/Word/PowerPoint unproven on Linux.
internal static class BughuntDb2107Tests
{
    private static Action<bool, string> _check;
    private static void Check(bool ok, string name) { _check(ok, name); }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        SumProductErrors();
        JalaliAndCap();
        MixedUnitAndCumulative();
        LeaveWarehouseExpanded();
        MobileImei();
        WordPptGuards();
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name + " (" + string.Join("; ", errors) + ")");
        return spec;
    }

    private static bool Rejected(string json, string fragment)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        return spec == null &&
               string.Join("; ", errors).Contains(fragment);
    }

    private static void SumProductErrors()
    {
        string longText = new string('ل', 300);
        var criteria = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("A", longText),
            new KeyValuePair<string, string>("K", "<>لغو")
        };
        string sumIfs = FormulaCatalog.SumIfs("S", "B", 5, 204, criteria);
        Check(sumIfs.Contains("IFERROR((") &&
              sumIfs.Contains("SUMPRODUCT(IF((") &&
              sumIfs.EndsWith("$B$5:$B$204,0))"),
            "db2107 sumproduct: criteria+exclusion IFERROR, IF sum form");
        string countIf = FormulaCatalog.CountIf("S", "A", 5, 204, longText);
        Check(countIf.StartsWith("=SUMPRODUCT(--(IFERROR(("),
            "db2107 sumproduct: long COUNTIF factor IFERROR");
        string average = FormulaCatalog.AverageIfs("S", "B", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("K", "<>لغو")
            });
        Check(average.Contains("SUMPRODUCT(ISNUMBER(") &&
              average.Contains("(IFERROR(("),
            "db2107 sumproduct: average guard factor IFERROR");
        string distinct = FormulaCatalog.DistinctCount("S", "B", 5, 204);
        Check(distinct.Contains("IFERROR((") &&
              distinct.Contains("MMULT(--IFERROR(((") &&
              distinct.Contains(",1)))"),
            "db2107 sumproduct: distinct count error rows excluded");
        string lookup = FormulaCatalog.LookupValue("$C5", "S", "B", "E", 5, 204);
        Check(lookup.Contains("MATCH(1,INDEX(IFERROR(--("),
            "db2107 lookup: long-key match array error-safe");
        string max = ExcelAnalysisPlanner.AggregationFormula(
            "max", "فروش", "F", 5, 204, "G", "افغانی");
        Check(max.Contains("(IFERROR(("),
            "db2107 aggregate guard: currency match IFERROR");
    }

    private static void JalaliAndCap()
    {
        // Leap residues pinned against the real calendar, all years.
        var residues = new[] { 1, 5, 9, 13, 17, 22, 26, 30 };
        bool leapOk = true;
        for (int y = 1200; y <= 1600; y++)
        {
            bool formulaLeap = (residues.Contains(y % 33) &&
                                y != 1502 && y != 1535) ||
                               y == 1503 || y == 1536;
            if (JalaliCalendar.IsLeapYear(y) != formulaLeap)
                leapOk = false;
        }
        Check(leapOk, "db2107 jalali: 33-year leap residues exact 1200-1600");
        string rule = FormulaCatalog.JalaliDateValidationRule("B", 5);
        // db2207: the readable 2,422-char rule exceeded Excel's
        // 255-char Validation.Add Formula1 cap and real Excel
        // rejected the stage; the compact bitmask form is exact
        // and fits (leap logic pinned below for every year).
        Check(rule.StartsWith("=IFERROR(AND(") &&
              rule.Length <= 255 &&
              rule.Contains("MOD(1145184802/2^MOD(LEFT(") &&
              rule.Contains("CHOOSE(--MID(") &&
              rule.EndsWith(",FALSE)"),
            "db2107 jalali: validation rule shape (<=255, db2207)");

        var spec = Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"date\",\"label\":\"تاریخ\",\"type\":\"jalali-date\",\"required\":true}," +
            "{\"key\":\"due\",\"label\":\"سررسید\",\"type\":\"jalali-date\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}," +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}]," +
            "\"rows\":[{\"date\":\"1403/07/15\",\"amount\":2500000000000,\"qty\":1}]}]}",
            "db2107 jalali/cap spec parses (2.5 trillion sample)");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        Func<string, JObject> args = id =>
        {
            var st = plan.Stages.FirstOrDefault(s => s.Id == id);
            return st == null ? null : st.Args["args"] as JObject;
        };
        var dateVal = plan.Stages.FirstOrDefault(
            s => s.Id == "db-validate-sales-date");
        Check(dateVal != null &&
              (string)dateVal.Args["capability"] ==
                  "validation.custom_formula" &&
              !(bool)args("db-validate-sales-date")["ignoreBlank"] &&
              ((string)args("db-validate-sales-date")["formula"])
                  .Contains("MOD("),
            "db2107 jalali: required custom validation, ignoreBlank=false");
        var dueVal = plan.Stages.FirstOrDefault(
            s => s.Id == "db-validate-sales-due");
        Check(dueVal != null &&
              (string)dueVal.Args["capability"] ==
                  "validation.custom_formula" &&
              (bool)args("db-validate-sales-due")["ignoreBlank"],
            "db2107 jalali: optional custom validation too");
        Check(args("db-validate-sales-date") != null &&
              ((string)args("db-validate-sales-date")["errorMessage"])
                  .Contains("1403/07/15") &&
              !plan.Stages.Any(s => s.Id.EndsWith("-alert")),
            "db2107 jalali: alert text rides validation stage");
        Check((string)args("db-validate-sales-amount")["max"] ==
                  "999999999999999" &&
              (string)args("db-validate-sales-amount")["min"] ==
                  "-999999999999999" &&
              args("db-validate-sales-amount")["address"] != null,
            "db2107 cap: validation bounds match 15-digit sample cap");
    }

    private static void MixedUnitAndCumulative()
    {
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"compose\":" +
            "[\"product\",\"sale\",\"purchase\"]}",
            "db2107 mixed-unit compose parses");
        if (spec != null)
        {
            var product = spec.Entities.FirstOrDefault(
                e => e.Primitive == "product");
            Check(product != null &&
                  AccountingSemantics.UnitField(product) != null,
                "db2107 mixed-unit: product unit field detected");
            Check(spec.Summary.Metrics.Any(m =>
                      m.Aggregate == "sumif" && m.Field == "unit" &&
                      m.SumField == "stock" && m.Criteria == "کیلو") &&
                  !spec.Summary.Metrics.Any(m =>
                      m.Aggregate == "sum" && m.Field == "stock"),
                "db2107 mixed-unit: auto-summary splits stock per unit");
            var plan = DatabaseCompiler.Compile(spec);
            string stages = string.Join("\n",
                plan.Stages.Select(s => s.Id + " " + s.Args));
            Check(stages.Contains("مجموع کیلو") &&
                  stages.Contains("مجموع لیتر"),
                "db2107 mixed-unit: totals rows split per unit");
        }
        Check(Rejected(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"دانه\",\"کیلو\",\"لیتر\"]}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"number\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"unit\":\"کیلو\",\"stock\":5}]}]," +
            "\"summary\":{\"metrics\":[{\"label\":\"مجموع موجودی\",\"entity\":\"goods\",\"field\":\"stock\",\"aggregate\":\"sum\"}]}}",
            "mixes units"),
            "db2107 mixed-unit: explicit plain stock sum rejected");
        Check(Rejected(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"کد\",\"type\":\"id\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"amount\":5}]}]," +
            "\"summary\":{\"metrics\":[{\"label\":\"مجموع کد\",\"entity\":\"goods\",\"field\":\"id\",\"aggregate\":\"sum\"}]}}",
            "auto id sequence"),
            "db2107 id: explicit sum over id rejected");
        // Cumulative cash balance sum rejected; movement sum accepted.
        var cash = Parse(
            "{\"title\":\"دفتر\",\"language\":\"fa\",\"compose\":[\"cash_book\"]}",
            "db2107 cash_book compose parses");
        if (cash != null)
        {
            var book = cash.Entities.FirstOrDefault(
                e => e.Primitive == "cash_book");
            Check(book != null && AccountingSemantics.IsCumulative(
                      book, book.Field("balance")),
                "db2107 cumulative: cash balance is cumulative");
            Check(!cash.Summary.Metrics.Any(m => m.Field == "balance"),
                "db2107 cumulative: auto-summary never sums balance");
        }
        Check(Rejected(
            "{\"title\":\"t\",\"language\":\"fa\",\"compose\":[\"cash_book\"]," +
            "\"summary\":{\"metrics\":[{\"label\":\"مانده\",\"entity\":\"cash_book\",\"field\":\"balance\",\"aggregate\":\"sum\"}]}}",
            "cumulative"),
            "db2107 cumulative: explicit balance sum rejected");
    }

    private static void LeaveWarehouseExpanded()
    {
        var spec = Parse(
            "{\"title\":\"دفتر\",\"language\":\"fa\",\"compose\":" +
            "[\"gov_employee\",\"leave\",\"warehouse_issue\"]}",
            "db2107 leave/warehouse compose parses");
        if (spec != null)
        {
            var leave = spec.Entities.FirstOrDefault(
                e => e.Primitive == "leave");
            Check(leave != null && leave.Field("year") != null &&
                  leave.Field("year").Required,
                "db2107 leave: required year field");
            var term = leave == null ? null
                : leave.Field("remaining").AggregateTerms[0];
            Check(term != null && term.ExtraMatches != null &&
                  term.ExtraMatches.Any(x => x.Key == "year") &&
                  term.ExtraMatches.Any(x => x.Key == "leave_type"),
                "db2107 leave: balance matches employee+year+type");
            var plan = DatabaseCompiler.Compile(spec);
            string stages = string.Join("\n",
                plan.Stages.Select(s => s.Args.ToString()));
            Check(stages.Contains("SUMIFS(") &&
                  stages.Contains("ExactText") == false,
                "db2107 leave: compiled aggregate present");
            var wh = spec.Entities.FirstOrDefault(
                e => e.Primitive == "warehouse_issue");
            Check(wh != null && wh.Field("unit").Type == "choice" &&
                  wh.Field("remaining").AggregateTerms.All(t =>
                      t.ExtraMatches != null &&
                      t.ExtraMatches.Any(x => x.Key == "unit")) &&
                  wh.Field("total_value").Formula == "{qty_in}*{unit_price}",
                "db2107 warehouse: unit choice, item+unit on-hand, per-row value");
        }
        // Two-year evaluator: 1403 uses 18, 1404 first row 5 of 20.
        var twoYear = Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"leave\",\"sheet\":\"رخصتی‌ها\",\"title\":\"رخصتی‌ها\",\"fields\":[" +
            "{\"key\":\"employee\",\"label\":\"کارمند\",\"type\":\"text\"}," +
            "{\"key\":\"leave_type\",\"label\":\"نوع\",\"type\":\"choice\",\"choices\":[\"تفریحی\",\"مریضی\"]}," +
            "{\"key\":\"year\",\"label\":\"سال\",\"type\":\"number\"}," +
            "{\"key\":\"days\",\"label\":\"روز\",\"type\":\"number\"}," +
            "{\"key\":\"entitlement\",\"label\":\"استحقاق\",\"type\":\"number\"}," +
            "{\"key\":\"remaining\",\"label\":\"مانده\",\"type\":\"formula\",\"aggregate\":{\"baseField\":\"entitlement\",\"selfMatchField\":\"employee\",\"terms\":[{\"entity\":\"leave\",\"matchField\":\"employee\",\"valueField\":\"days\",\"sign\":-1,\"extraMatches\":[{\"matchField\":\"year\",\"selfMatchField\":\"year\"},{\"matchField\":\"leave_type\",\"selfMatchField\":\"leave_type\"}]}]}}," +
            "{\"key\":\"approved\",\"label\":\"منظور\",\"type\":\"choice\",\"choices\":[\"منظور\",\"رد\"]}]," +
            "\"rows\":[" +
            "{\"employee\":\"احمد\",\"leave_type\":\"تفریحی\",\"year\":1403,\"days\":18,\"entitlement\":20,\"approved\":\"منظور\"}," +
            "{\"employee\":\"احمد\",\"leave_type\":\"تفریحی\",\"year\":1404,\"days\":5,\"entitlement\":20,\"approved\":\"منظور\"}," +
            "{\"employee\":\"احمد\",\"leave_type\":\"مریضی\",\"year\":1404,\"days\":3,\"entitlement\":10,\"approved\":\"منظور\"}]}]}",
            "db2107 leave two-year spec parses");
        if (twoYear != null)
        {
            var entity = twoYear.Entity("leave");
            double value;
            bool ok = DatabaseCompiler.TryEvaluateFormula(twoYear, entity,
                entity.Field("remaining"), entity.Rows[1], out value);
            Check(ok && Math.Abs(value - 15) < 1e-9,
                "db2107 leave: 1404 balance 15, not 20-23 (got " +
                value + ")");
            ok = DatabaseCompiler.TryEvaluateFormula(twoYear, entity,
                entity.Field("remaining"), entity.Rows[2], out value);
            Check(ok && Math.Abs(value - 7) < 1e-9,
                "db2107 leave: sick balance separate (got " + value + ")");
        }
        Check(Rejected(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"leave\",\"sheet\":\"رخصتی\",\"title\":\"رخصتی\",\"fields\":[" +
            "{\"key\":\"from_date\",\"label\":\"از\",\"type\":\"jalali-date\"}," +
            "{\"key\":\"to_date\",\"label\":\"تا\",\"type\":\"jalali-date\"}," +
            "{\"key\":\"days\",\"label\":\"روز\",\"type\":\"number\"}]," +
            "\"rows\":[{\"from_date\":\"1403/07/01\",\"to_date\":\"1403/07/05\",\"days\":30}]}]}",
            "inclusive Jalali span"),
            "db2107 leave: days must match date span in samples");
        var student = Parse(
            "{\"title\":\"مکتب\",\"language\":\"fa\",\"compose\":[\"student\"]}",
            "db2107 student compose parses");
        if (student != null)
            Check(!student.Summary.Metrics.Any(m =>
                      m.Aggregate == "sum"),
                "db2107 expanded: student register has no amount/qty sums");
        var invoice = Parse(
            "{\"title\":\"بل\",\"language\":\"fa\",\"compose\":[\"invoice\"]}",
            "db2107 invoice compose parses");
        if (invoice != null)
            Check(invoice.Summary.Metrics.Any(m =>
                      m.Aggregate == "sum" && m.Field == "amount"),
                "db2107 expanded: invoice keeps amount total");
    }

    private static void MobileImei()
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load("mobile_shop",
            new JObject { ["organization"] = "نمونه" }, out errors);
        Check(spec != null, "db2107 mobile template loads (" +
            string.Join("; ", errors) + ")");
        if (spec == null) return;
        var phones = spec.Entity("phones");
        var stock = phones.Field("stock");
        Check(stock.AggregateSelfMatchField == "imei" &&
              stock.AggregateTerms.Count == 1 &&
              stock.AggregateTerms[0].Entity == "sales" &&
              stock.AggregateTerms[0].MatchField == "imei" &&
              stock.AggregateTerms[0].ValueField == null,
            "db2107 imei: stock per device, sales counted by imei");
        Check(phones.Rows.All(r =>
                  Convert.ToDouble(r["opening_stock"]) == 1),
            "db2107 imei: every sample device opening_stock 1");
        Check(spec.Entity("sales").Field("imei").Type == "lookup",
            "db2107 imei: sale imei is a lookup to phones");
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan.Stages.Any(s => s.Id == "db-uniq-phones-imei"),
            "db2107 imei: duplicate highlight stage exists");
        var val = plan.Stages.FirstOrDefault(
            s => s.Id == "db-uniqval-phones-imei");
        Check(val != null &&
              (string)val.Args["capability"] ==
                  "validation.custom_formula" &&
              val.Args.ToString().Contains("SUMPRODUCT(--("),
            "db2107 imei: uniqueness validation rule");
        double value;
        bool ok = DatabaseCompiler.TryEvaluateFormula(spec, phones,
            stock, phones.Rows[0], out value);
        Check(ok && Math.Abs(value) < 1e-9,
            "db2107 imei: sold sample device stock 0 (got " + value + ")");
        ok = DatabaseCompiler.TryEvaluateFormula(spec, phones,
            stock, phones.Rows[2], out value);
        Check(ok && Math.Abs(value - 1) < 1e-9,
            "db2107 imei: unsold sample device stock 1 (got " + value + ")");
    }

    private static void WordPptGuards()
    {
        // Explicit JSON null is absent in journal guard maths.
        var args = JObject.Parse("{\"bold\":null,\"width\":null}");
        Check(!PowerPointFidelity.ShapeChangedFields(
                  "shape.format", args).Contains("Bold") &&
              !PowerPointFidelity.ShapeChangedFields(
                  "shape.position", args).Contains("Width"),
            "db2107 ppt null: explicit null changes no field");
        var args2 = JObject.Parse("{\"bold\":true}");
        Check(PowerPointFidelity.ShapeChangedFields(
                  "shape.format", args2).Contains("Bold"),
            "db2107 ppt null: real bold still counts");

        string root = null;
        for (var dir = new DirectoryInfo(
                AppDomain.CurrentDomain.BaseDirectory);
             dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            { root = dir.FullName; break; }
        Check(root != null, "db2107 repo root found for source pins");
        if (root == null) return;
        Func<string, string> read = rel => File.ReadAllText(Path.Combine(
            root, rel.Replace('/', Path.DirectorySeparatorChar)));
        string engine = read(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("alignment must be left, center, right or justify") &&
              engine.Contains("mode must be content, window or fixed") &&
              engine.Contains("type must be nextPage, continuous, evenPage or oddPage") &&
              engine.Contains("orientation must be portrait or landscape"),
            "db2107 word: enum args whitelist-throw, no silent fallback");
        Check(engine.IndexOf("int ole=CapabilityArgs.ColorOle",
                  StringComparison.Ordinal) <
              engine.IndexOf("s.FollowMasterBackground",
                  StringComparison.Ordinal) &&
              engine.Contains("string url=OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl"),
            "db2107 ppt: validate before mutate (background/hyperlink)");
        string ppt = read(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(engine.Contains("explicit slide index required") &&
              ppt.Contains("is ambiguous (\"+namedCount+\" shapes)") &&
              engine.Contains("cannot be journal-reverted"),
            "db2107 ppt: explicit slide + unambiguous shape + disclosure");
        int validateTarget = ppt.IndexOf("private static void ValidateTarget",
            StringComparison.Ordinal);
        int duplicate = ppt.IndexOf("already exists", validateTarget,
            StringComparison.Ordinal);
        Check(ppt.Contains("عنوان نمودار در اسلاید") &&
              !ppt.Contains("شمارهٔ اسلاید \" + SlideArg(a) +"),
            "db2107 ppt preview: chart title fa text correct");
        Check(validateTarget >= 0 && duplicate > validateTarget &&
              duplicate < ppt.IndexOf("public static string DescribePreview(Ppt.Presentation",
                  StringComparison.Ordinal),
            "db2107 ppt: section.rename duplicate refused at preview");
    }
}
