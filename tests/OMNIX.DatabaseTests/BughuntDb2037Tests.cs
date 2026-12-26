using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Bug hunt 2026-12-23 20:37 (database/Excel lane): blank-required gap.
// Excel data validation is evaluated only when a value is entered
// (Microsoft Learn, Validation.Value); a required cell left blank —
// or cleared with Delete/paste — never alerts, and IgnoreBlank was
// hardcoded true on every validation capability, so even an edited
// blank stayed "valid". Fix: ignoreBlank argument on all validation
// capabilities (required fields pass false), a started-row
// conditional-format highlight per required column, and an
// incomplete-rows counter in the summary. COM apply paths are
// source-pinned; compiler/formula logic is exercised directly.
// Real Excel remains unproven on Linux.
internal static class BughuntDb2037Tests
{
    private static Action<bool, string> _check;

    private static void Check(bool ok, string name) { _check(ok, name); }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        RequiredGuard();
        FormulaShapes();
        MoneyAndRatio();
        SourcePins();
    }

    private static DatabaseSpec Parse(string json)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null,
            "db2037 spec parses (" + string.Join("; ", errors) + ")");
        return spec;
    }

    private static void RequiredGuard()
    {
        // دوکان فروش: required name + required choice + optional note
        // + optional money. Required validation must carry
        // ignoreBlank=false, optional true; both required columns get
        // a highlight stage; summary gains the incomplete counter.
        var spec = Parse(
            "{\"title\":\"t\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Customer\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"kind\",\"label\":\"Kind\",\"type\":\"choice\",\"required\":true,\"choices\":[\"cash\",\"credit\"]}," +
            "{\"key\":\"note\",\"label\":\"Note\",\"type\":\"text\"}," +
            "{\"key\":\"amount\",\"label\":\"Amount (AFN)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"Ahmad\",\"kind\":\"cash\",\"amount\":100}]}]}");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);

        Func<string, JObject> stageArgs = id =>
        {
            var stage = plan.Stages.FirstOrDefault(s => s.Id == id);
            return stage == null ? null
                : stage.Args["args"] as JObject;
        };
        var nameVal = stageArgs("db-validate-sales-name");
        Check(nameVal != null && nameVal["ignoreBlank"] != null &&
              !(bool)nameVal["ignoreBlank"],
            "db2037 required text validation ignoreBlank=false");
        var kindVal = stageArgs("db-validate-sales-kind");
        Check(kindVal != null && kindVal["ignoreBlank"] != null &&
              !(bool)kindVal["ignoreBlank"],
            "db2037 required choice validation ignoreBlank=false");
        var amountVal = stageArgs("db-validate-sales-amount");
        Check(amountVal != null && amountVal["ignoreBlank"] != null &&
              (bool)amountVal["ignoreBlank"],
            "db2037 optional money validation ignoreBlank=true");

        var reqName = plan.Stages.FirstOrDefault(
            s => s.Id == "db-req-sales-name");
        Check(reqName != null && reqName.Cosmetic,
            "db2037 required name highlight stage exists (cosmetic)");
        if (reqName != null)
        {
            var args = reqName.Args["args"] as JObject;
            string formula = (string)args["formula"];
            Check((string)reqName.Args["capability"] ==
                      "conditional.formula" &&
                  (string)args["address"] == "B5:B204" &&
                  formula.StartsWith("=AND(IFERROR(TRIM($B5") &&
                  formula.Contains("$C5") && formula.Contains("$E5") &&
                  !formula.Contains("$B$5"),
                "db2037 highlight rule: started-row, relative row: " +
                formula);
            Check((string)args["fillColor"] == DesignSystem.DangerFill,
                "db2037 highlight uses danger fill");
        }
        Check(plan.Stages.Any(s => s.Id == "db-req-sales-kind"),
            "db2037 required choice highlight stage exists");
        Check(!plan.Stages.Any(s => s.Id == "db-req-sales-note") &&
              !plan.Stages.Any(s => s.Id == "db-req-sales-amount"),
            "db2037 optional fields get no highlight stage");

        var summary = plan.Stages.FirstOrDefault(
            s => s.Id == "db-summary");
        Check(summary != null, "db2037 summary stage exists");
        if (summary != null)
        {
            string json = summary.Args.ToString();
            Check(json.Contains("Incomplete rows (blank required)"),
                "db2037 summary has incomplete-rows counter");
            Check(json.Contains("SUMPRODUCT") &&
                  json.Contains("TRIM('Sales'!$B$5:$B$204"),
                "db2037 counter formula over required column");
        }

        // Lone required column: no other typed field, so no highlight
        // and no counter (filling it is the only way a row starts).
        var lone = Parse(
            "{\"title\":\"t\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"names\",\"sheet\":\"Names\",\"title\":\"Names\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"required\":true}]," +
            "\"rows\":[{\"name\":\"Ahmad\"}]}]}");
        if (lone != null)
        {
            var lonePlan = DatabaseCompiler.Compile(lone);
            Check(!lonePlan.Stages.Any(
                      s => s.Id.StartsWith("db-req-")),
                "db2037 lone required column gets no highlight");
            var loneSummary = lonePlan.Stages.FirstOrDefault(
                s => s.Id == "db-summary");
            Check(loneSummary == null ||
                  !loneSummary.Args.ToString()
                      .Contains("Incomplete rows"),
                "db2037 lone required column gets no counter");
        }

        // Persian spec: counter label is Persian, never English.
        var fa = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام مشتری\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"احمد\",\"amount\":100}]}]}");
        if (fa != null)
        {
            var faPlan = DatabaseCompiler.Compile(fa);
            var faSummary = faPlan.Stages.FirstOrDefault(
                s => s.Id == "db-summary");
            Check(faSummary != null &&
                  faSummary.Args.ToString().Contains("ردیف ناقص"),
                "db2037 Persian counter label");
            var faReq = faPlan.Stages.FirstOrDefault(
                s => s.Id == "db-req-sales-name");
            Check(faReq != null &&
                  faReq.Description.Contains("برجسته"),
                "db2037 Persian highlight description");
        }
    }

    private static void FormulaShapes()
    {
        string counter = FormulaCatalog.MissingRequiredCount(
            "Sales", new List<string> { "A", "B" },
            new List<string> { "A" }, 5, 204, null);
        Check(counter.StartsWith("=SUMPRODUCT(--((") &&
              counter.Contains("TRIM('Sales'!$A$5:$A$204&\"\")") &&
              counter.Contains("IFERROR"),
            "db2037 counter formula shape: " + counter);

        string excluded = FormulaCatalog.MissingRequiredCount(
            "Sales", new List<string> { "A", "B" },
            new List<string> { "A" }, 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("B", "<>لغو")
            });
        Check(excluded.Contains("<>\"لغو\""),
            "db2037 counter honours لغو exclusion");

        string rule = FormulaCatalog.RequiredMissingRule(
            "B", new List<string> { "A", "C" }, 5);
        Check(rule == "=AND(IFERROR(TRIM($B5&\"\"),\"x\")=\"\"," +
                      "((IFERROR(TRIM($A5&\"\"),\"x\")<>\"\")+" +
                      "(IFERROR(TRIM($C5&\"\"),\"x\")<>\"\"))>0)",
            "db2037 highlight rule exact shape: " + rule);

        bool threw = false;
        try
        {
            FormulaCatalog.RequiredMissingRule(
                "B", new List<string>(), 5);
        }
        catch (ArgumentException) { threw = true; }
        Check(threw, "db2037 highlight rule refuses no other columns");
    }

    private static void MoneyAndRatio()
    {
        // USD cents inherited from operand label: total labelled
        // just «مجموع» over {qty}*{rate (دالر)} must round to cents.
        var qty = new DbField { Key = "qty", Label = "تعداد",
            Type = "number" };
        var rate = new DbField { Key = "rate", Label = "نرخ (دالر)",
            Type = "money" };
        var total = new DbField { Key = "total", Label = "مجموع",
            Type = "formula", Formula = "{qty}*{rate}" };
        var entity = new DbEntity { Key = "sales",
            Fields = new List<DbField> { qty, rate, total } };
        Check(AccountingSemantics.MoneyDecimals(entity, total) == 2,
            "db2037 USD cents inherited from operand label");

        // Excel midpoint rounding: ROUND(2.675,2)=2.68 in Excel.
        Check(Math.Abs(AccountingSemantics.RoundMoney(
                  entity, total, 2.675) - 2.68) < 1e-9,
            "db2037 RoundMoney 2.675 -> 2.68 (Excel)");
        Check(Math.Abs(AccountingSemantics.RoundMoney(
                  entity, total, 1.005) - 1.01) < 1e-9,
            "db2037 RoundMoney 1.005 -> 1.01 (Excel)");
        Check(Math.Abs(AccountingSemantics.RoundMoney(
                  entity, total, -2.675) + 2.68) < 1e-9,
            "db2037 RoundMoney -2.675 -> -2.68 (Excel)");

        // Spaced/parenthesised ratio division is not money.
        var profit = new DbField { Key = "profit", Label = "سود",
            Type = "money" };
        var sales = new DbField { Key = "sales", Label = "فروش",
            Type = "money" };
        var ratio = new DbField { Key = "ratio", Label = "نسبت سود",
            Type = "formula", Formula = "{profit} / ({sales})" };
        var ratioEntity = new DbEntity { Key = "shop",
            Fields = new List<DbField> { profit, sales, ratio } };
        Check(!AccountingSemantics.IsMoneyLike(ratioEntity, ratio),
            "db2037 spaced ratio division is not money-like");
        Check(AccountingSemantics.MoneyDecimals(
                  ratioEntity, ratio) == null,
            "db2037 ratio keeps full precision (no ROUND)");

        // Year fields display without thousands separator.
        var spec = new DatabaseSpec { Language = "fa" };
        var year = new DbField { Key = "year", Label = "سال",
            Type = "number" };
        Check(DesignSystem.NumberFormatFor(spec, year) ==
                  DesignSystem.IdFormat,
            "db2037 year format has no thousands separator");
        var count = new DbField { Key = "count", Label = "تعداد",
            Type = "number" };
        Check(DesignSystem.NumberFormatFor(spec, count) ==
                  DesignSystem.DecimalFormat,
            "db2037 ordinary count keeps thousands separator");
    }

    private static void SourcePins()
    {
        string root = null;
        for (var dir = new DirectoryInfo(
                AppDomain.CurrentDomain.BaseDirectory);
             dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            { root = dir.FullName; break; }
        Check(root != null, "db2037 repo root found for source pins");
        if (root == null) return;
        Func<string, string> read = rel => File.ReadAllText(Path.Combine(
            root, rel.Replace('/', Path.DirectorySeparatorChar)));

        string engine = read(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("r.Validation.IgnoreBlank=ignoreBlank") &&
              engine.Contains("r.Validation.IgnoreBlank!=ignoreBlank"),
            "db2037 validation.list applies+verifies ignoreBlank");
        string ext = read(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        Check(ext.Contains("r.Validation.IgnoreBlank=ignoreBlank") &&
              ext.Contains("r.Validation.IgnoreBlank!=ignoreBlank"),
            "db2037 whole/decimal/date apply+verify ignoreBlank");
        string excel = read(
            "src/OMNIX.Core/Context/OfficeCapabilityExcel.cs");
        Check(excel.Contains("r.Validation.IgnoreBlank = ignoreBlank") &&
              excel.Contains("r.Validation.IgnoreBlank == ignoreBlank"),
            "db2037 text_length/time/custom apply+verify ignoreBlank");
        string plan = read(
            "src/OMNIX.Core/Context/ExcelCapabilityPlan.cs");
        int validations = 0, idx = 0;
        while ((idx = plan.IndexOf(
                   "B(a, \"ignoreBlank\", true)", idx,
                   StringComparison.Ordinal)) >= 0)
        { validations++; idx++; }
        Check(validations >= 6,
            "db2037 plan validates ignoreBlank on all validation " +
            "capabilities (" + validations + ")");
        string wordLane = read("src/OMNIX.Core/Tools/WordLane.cs");
        Check(wordLane.Contains(
                  "inside this document (no external URL). ") &&
              wordLane.Contains("cannot be journal-reverted"),
            "db2037 hyperlink.bookmark preview discloses no journal revert");
        string wordCap = read(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        Check(wordCap.Contains("RequireNoReplies(comment)") &&
              wordCap.Contains("wdMainTextStory"),
            "db2037 comment replies + table story/nesting guards");
        string ppt = read(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(ppt.Contains("\"FirstSlide\"") &&
              ppt.Contains("\"SlidesCount\""),
            "db2037 section preview names the actual section");
        Check(!engine.Contains(".IgnoreBlank=true") &&
              !ext.Contains(".IgnoreBlank=true") &&
              !excel.Contains(".IgnoreBlank = true"),
            "db2037 no hardcoded IgnoreBlank=true remains");
    }
}
