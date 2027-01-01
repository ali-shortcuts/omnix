using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Agent;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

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
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null) { _check(ok, name, detail); }

    public static void Run(Action<bool, string> check)
    {
        _check = (ok, n, d) => check(ok, n);
        OptionalZeroBlank();
        ArabicFoldSemantics();
        MoneyLikeCurrencies();
        NumericLookupTarget();
        TypePayloadContradiction();
        SummaryCapWarning();
        OfficeSupplyComposes();
        DocumentCompilerInvisible();
        JsonNullCells();
        TextToColumnsUnterminated();
        AfghanNormalizeWhitespace();
        NumberFormatHiding();
        CitationColumnBeyondZ();
        AfghanReferenceFold();
        WordCaretDigit();
        JournalOversizeEntry();
        SourceContracts();
        RequiredGuard();
        FormulaShapes();
        MoneyAndRatio();
        SourcePins();
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    { Run((ok, name) => check(ok, name, null)); }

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
            "\"rows\":[{\"name\":\"Ahmad\",\"kind\":\"cash\",\"amount\":100},{\"amount\":50}]}]}");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);

        Func<string, JObject> stageArgs = field =>
            StageLookup.ValidationItem(plan, spec, "sales", field);
        var nameVal = stageArgs("name");
        Check(nameVal != null && nameVal["ignoreBlank"] != null &&
              !(bool)nameVal["ignoreBlank"],
            "db2037 required text validation ignoreBlank=false");
        var kindVal = stageArgs("kind");
        Check(kindVal != null && kindVal["ignoreBlank"] != null &&
              !(bool)kindVal["ignoreBlank"],
            "db2037 required choice validation ignoreBlank=false");
        var amountVal = stageArgs("amount");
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
                  (string)args["address"] == "B5:C204" &&
                  formula.StartsWith("=AND(IFERROR(TRIM(B5") &&
                  formula.Contains("$C5") && formula.Contains("$E5") &&
                  !formula.Contains("$B$5"),
                "db2037 highlight rule: started-row, relative row: " +
                formula);
            Check((string)args["fillColor"] == DesignSystem.DangerFill,
                "db2037 highlight uses danger fill");
        }
        Check(StageLookup.RequiredHighlightCovers(plan, spec,
                  "sales", "kind"),
            "db2037 required choice highlight stage exists");
        Check(!StageLookup.RequiredHighlightCovers(plan, spec,
                  "sales", "note") &&
              !StageLookup.RequiredHighlightCovers(plan, spec,
                  "sales", "amount"),
            "db2037 optional fields get no highlight stage");

        var summary = plan.Stages.FirstOrDefault(
            s => s.Id == "db-summary");
        Check(summary != null, "db2037 summary stage exists");
        if (summary != null)
        {
            string json = summary.Args.ToString();
            // Ali 2026-12-31: incomplete/zero filler rows are not
            // dashboard rows.
            Check(!json.Contains("Incomplete rows"),
                "db2037 summary has no incomplete-rows filler");
            Check(json.Contains("\"nav\""),
                "db2037 summary design carries top nav tabs");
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
            "\"rows\":[{\"name\":\"احمد\",\"amount\":100},{\"amount\":50}]}]}");
        if (fa != null)
        {
            var faPlan = DatabaseCompiler.Compile(fa);
            var faSummary = faPlan.Stages.FirstOrDefault(
                s => s.Id == "db-summary");
            Check(faSummary != null &&
                  !faSummary.Args.ToString().Contains("ردیف ناقص"),
                "db2037 Persian summary has no incomplete filler");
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

    private static DatabaseSpec Parse(string json, out List<string> errors)
    { return DatabaseSpecParser.Parse(json, out errors); }

    private static void OptionalZeroBlank()
    {
        // labour+parts are both optional-zero: the presence guard
        // vanished, so every blank capacity row showed total 0
        // (and summary averages counted ~199 zeros).
        List<string> errors;
        var spec = Parse(
            @"{""title"":""کارها"",""language"":""fa"",""entities"":[" +
            @"{""key"":""jobs"",""sheet"":""کارها"",""title"":""کارها"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""labour"",""label"":""اجرت"",""type"":""money""}," +
            @"{""key"":""parts"",""label"":""پرزه"",""type"":""money""}," +
            @"{""key"":""total"",""label"":""مجموع"",""type"":""formula""," +
            @"""formula"":""{labour}+{parts}"",""total"":true}],""rows"":[]}]}",
            out errors);
        Check(spec != null, "bughunt-db2037: optional-zero spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        string formulas = plan.Stages
            .Select(s => s.Args == null ? "" : s.Args.ToString())
            .Aggregate("", (a, b) => a + b);
        Check(formulas.Contains("COUNT($B") &&
              formulas.Contains("COUNT($C"),
            "bughunt-db2037: all-optional formula keeps a presence guard",
            formulas.Length > 400 ? formulas.Substring(0, 400) : formulas);
    }

    private static DbField ChoiceField(params string[] choices)
    {
        return new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>(choices)
        };
    }

    private static void ArabicFoldSemantics()
    {
        // Arabic-keyboard ي/ك spellings are the same Dari words;
        // برگشتي rows entered every total because exclusion matched
        // only the Persian ی spelling.
        Check(AccountingSemantics.ExcludedValuesFor(
                ChoiceField("تکمیل", "برگشتي")).Length == 1,
            "bughunt-db2037: Arabic-yeh برگشتي is excluded");
        Check(AccountingSemantics.ExcludedValuesFor(
                ChoiceField("لغو شده")).Length == 1,
            "bughunt-db2037: NBSP لغو شده is excluded");
        Check(AccountingSemantics.ExcludedValuesFor(
                ChoiceField("لغو​")).Length == 1,
            "bughunt-db2037: ZWSP لغو is excluded");
        Check(AccountingSemantics.ExcludedValuesFor(
                ChoiceField("مردود", "ردیف")).Length == 0,
            "bughunt-db2037: مردود/ردیف still not excluded");
        var percent = new DbField
        { Key = "disc", Label = "تخفیف ٪", Type = "number" };
        Check(AccountingSemantics.IsPercentLike(percent),
            "bughunt-db2037: Arabic percent sign ٪ is percent-like");
        var percentFa = new DbField
        { Key = "disc", Label = "فيصدي تخفیف", Type = "number" };
        Check(AccountingSemantics.IsPercentLike(percentFa),
            "bughunt-db2037: Arabic-yeh فيصدي is percent-like");
    }

    private static void MoneyLikeCurrencies()
    {
        foreach (string label in new[]
                 { "نرخ (پوند)", "نرخ (روپیه)", "نرخ (ریال)",
                   "نرخ (£)", "نرخ (€)", "نرخ ($)", "نرخ (افغاني)" })
        {
            var field = new DbField
            { Key = "rate", Label = label, Type = "number" };
            Check(AccountingSemantics.IsMoneyLike(field),
                "bughunt-db2037: money-like label " + label);
        }
    }

    private static void NumericLookupTarget()
    {
        // Lookup cells are text; MATCH against a numeric code column
        // is type-sensitive, so every pull stayed blank while the
        // build reported success (the id case already refused).
        List<string> errors;
        var bad = Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""products"",""sheet"":""اجناس"",""title"":""اجناس"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""code"",""label"":""کد"",""type"":""number""}," +
            @"{""key"":""price"",""label"":""نرخ"",""type"":""money""}]," +
            @"""rows"":[{""code"":123,""price"":500}]}," +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""item"",""label"":""جنس"",""type"":""lookup""," +
            @"""lookup"":{""entity"":""products"",""field"":""code""}}]," +
            @"""rows"":[{""item"":""123""}]}]}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("lookup")),
            "bughunt-db2037: lookup on numeric code refused",
            string.Join("; ", errors));
    }

    private static void TypePayloadContradiction()
    {
        // Only type:"text" contradictions were refused; money+formula
        // silently dropped the formula and built a blank column.
        foreach (string fieldJson in new[]
        {
            @"{""key"":""total"",""label"":""مجموع"",""type"":""money"",""formula"":""{qty}*{rate}""}",
            @"{""key"":""status"",""label"":""حالت"",""type"":""number"",""choices"":[""تکمیل"",""لغو""]}",
            @"{""key"":""item"",""label"":""جنس"",""type"":""money"",""lookup"":{""entity"":""products"",""field"":""name""}}"
        })
        {
            List<string> errors;
            var bad = Parse(
                @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
                @"{""key"":""products"",""sheet"":""اجناس"",""title"":""اجناس"",""fields"":[" +
                @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
                @"{""key"":""name"",""label"":""نام"",""type"":""text""}],""rows"":[]}," +
                @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
                @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
                @"{""key"":""qty"",""label"":""تعداد"",""type"":""number""}," +
                @"{""key"":""rate"",""label"":""نرخ"",""type"":""money""}," +
                fieldJson + @"],""rows"":[]}]}",
                out errors);
            Check(bad == null &&
                  errors.Any(e => e.Contains("contradicts")),
                "bughunt-db2037: type/payload contradiction refused: " +
                    fieldJson.Substring(0, 40),
                string.Join("; ", errors));
        }
    }

    private static void SummaryCapWarning()
    {
        // 45 unit choices: per-unit metrics hit the 40 cap and the
        // last units vanished from گزارش with no warning, because
        // the warning only fired when a field had NO metric at all.
        string choices = string.Join(",", Enumerable.Range(1, 45)
            .Select(i => "\"واحد" + i + "\""));
        List<string> errors;
        var spec = Parse(
            @"{""title"":""موجودی"",""language"":""fa"",""entities"":[" +
            @"{""key"":""stock"",""sheet"":""موجودی"",""title"":""موجودی"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""qty"",""label"":""مقدار"",""type"":""number"",""total"":true}," +
            @"{""key"":""unit"",""label"":""واحد"",""type"":""choice""," +
            @"""choices"":[" + choices + @"]}],""rows"":[]}]}",
            out errors);
        Check(spec != null, "bughunt-db2037: 45-unit spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        Check(spec.Warnings.Any(w => w.Contains("40")),
            "bughunt-db2037: truncated per-unit summary warns",
            string.Join("; ", spec.Warnings));
    }

    private static void OfficeSupplyComposes()
    {
        // office_supply's detail label duplicated its unit label
        // (واحد/Unit), so the bare digit could never compose.
        List<string> errors;
        var spec = Parse(
            @"{""title"":""لوازم"",""language"":""fa""," +
            @"""compose"":[""office_supply""]}",
            out errors);
        Check(spec != null,
            "bughunt-db2037: office_supply composes (fa)",
            string.Join("; ", errors));
        var en = Parse(
            @"{""title"":""Supplies"",""language"":""en""," +
            @"""compose"":[""office_supply""]}",
            out errors);
        Check(en != null,
            "bughunt-db2037: office_supply composes (en)",
            string.Join("; ", errors));
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static void DocumentCompilerInvisible()
    {
        // Compiler claimed to mirror WordParagraphWriter.Validate
        // but compiled ZWNJ-only / LRM / ALM / soft-hyphen text the
        // writer then rejected mid-plan (half-built document).
        Check(Throws(() => DocumentCompiler.CompileWordParagraphs(
                JArray.Parse(@"[{""text"":""Title"",""role"":""title""}," +
                             @"{""text"":""‌"",""role"":""body""}]"),
                false)),
            "bughunt-db2037: ZWNJ-only paragraph refused at compile");
        Check(Throws(() => DocumentCompiler.CompileWordParagraphs(
                JArray.Parse(@"[{""text"":""a‎"",""role"":""body""}]"),
                false)),
            "bughunt-db2037: LRM paragraph refused at compile");
        Check(Throws(() => DocumentCompiler.CompileWordParagraphs(
                JArray.Parse(@"[{""text"":""a­"",""role"":""body""}]"),
                false)),
            "bughunt-db2037: soft-hyphen paragraph refused at compile");
        Check(Throws(() => DocumentCompiler.CompileDeck(
                JArray.Parse(@"[{""title"":""‌""}]"), 1)),
            "bughunt-db2037: ZWNJ-only slide title refused at compile");
        // Interior ZWNJ (می‌شود) stays legal.
        Check(!Throws(() => DocumentCompiler.CompileWordParagraphs(
                JArray.Parse(@"[{""text"":""می‌شود"",""role"":""body""}]"),
                true)),
            "bughunt-db2037: interior ZWNJ paragraph still compiles");
    }

    private static void JsonNullCells()
    {
        // {"formula":null,"date":...} is accepted by ValidatePlan
        // (JSON null = absent) but ExcelCellBatch treated the null
        // token as a formula and crashed / misformatted. COM file:
        // source contract on the null-aware guards.
        string batch = Source("src", "OMNIX.Core", "Tools",
            "ExcelCellBatch.cs");
        Check(batch.Contains("JTokenType.Null") &&
              !batch.Contains("token[\"formula\"]!=null"),
            "bughunt-db2037: cell batch treats JSON-null formula as absent");
        string builder = Source("src", "OMNIX.Core", "Tools",
            "ExcelTableBuilder.cs");
        Check(!builder.Contains("plan[\"uniqueName\"] != null && (bool)"),
            "bughunt-db2037: uniqueName JSON-null does not crash preview");
        string pure = Source("src", "OMNIX.Core", "Tools",
            "ExcelPureLogic.cs");
        Check(pure.Contains("ValidateNumberFormat"),
            "bughunt-db2037: table builder validates numberFormat shape");
    }

    private static void TextToColumnsUnterminated()
    {
        // Unterminated quoted field was never formula-checked: the
        // scanner only checked fields at a delimiter.
        Check(Throws(() =>
                OfficeWriteSafety.RejectFormulaLikeTextToColumnsFields(
                    "a,\"=WEBSERVICE(\"\"http://x\"\")", ',')),
            "bughunt-db2037: unterminated quoted formula field refused");
        Check(!Throws(() =>
                OfficeWriteSafety.RejectFormulaLikeTextToColumnsFields(
                    "a,\"متن عادی", ',')),
            "bughunt-db2037: unterminated quoted plain field allowed");
    }

    private static void AfghanNormalizeWhitespace()
    {
        Check(AfghanIntent.Normalize("دیتابیس\tتیل\r\nبساز") ==
              AfghanIntent.Normalize("دیتابیس تیل بساز"),
            "bughunt-db2037: tab/CR/LF collapse like space in Normalize",
            AfghanIntent.Normalize("دیتابیس\tتیل\r\nبساز"));
        Check(AfghanIntent.Normalize("fuel\tstation") == "fuel station",
            "bughunt-db2037: tab separates Latin words in Normalize");
    }

    private static void NumberFormatHiding()
    {
        // ";;;" renders every value blank; "\"Paid\"" displays a
        // fixed word regardless of value. Preview never showed the
        // format, so the spoof was approved unseen.
        Check(Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat(";;;")),
            "bughunt-db2037: hiding numberFormat ;;; refused");
        Check(Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("\"Paid\"")),
            "bughunt-db2037: literal-only numberFormat refused");
        Check(Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("0;;")),
            "bughunt-db2037: empty-section numberFormat refused");
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat(
                    "#,##0\" افغانی\";[Red](#,##0\" افغانی\")")),
            "bughunt-db2037: AFN money format still allowed");
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("yyyy-mm-dd")),
            "bughunt-db2037: date format still allowed");
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("0.00%")),
            "bughunt-db2037: percent format still allowed");
    }

    private static void CitationColumnBeyondZ()
    {
        // AddressCoversColumn compared column letters as strings:
        // "Z" > "AA" lexicographically, so grouped-fill citations
        // past column Z were dropped / mis-gated.
        string citation = Source("src", "OMNIX.Core", "Agent",
            "Database", "CellCitation.cs");
        Check(citation.Contains("ColumnNumber"),
            "bughunt-db2037: citation column compare is numeric");
    }

    private static void AfghanReferenceFold()
    {
        Check(AfghanReference.IsProvince("كابل"),
            "bughunt-db2037: Arabic-kaf كابل is a province");
        Check(AfghanReference.IsProvince("هرات") &&
              !AfghanReference.IsProvince("تهران"),
            "bughunt-db2037: province lookup unchanged otherwise");
        Check(AfghanReference.IsPhone("۰۷۹۹ ۱۲۳ ۴۵۶"),
            "bughunt-db2037: phone with NBSP separators accepted");
        Check(AfghanReference.IsPhone("+93‌799‌123‌456"),
            "bughunt-db2037: phone with ZWNJ separators accepted");
    }

    private static void WordCaretDigit()
    {
        // ^3 is not a Word code; refusing it broke ordinary math
        // text find/replace ("2^3") — a pre-existing red check.
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateWordFindReplace("2^3", "c^^d")),
            "bughunt-db2037: literal carets/digit caret allowed");
        Check(Throws(() =>
                OfficeWriteSafety.ValidateWordFindReplace("x", "^c")),
            "bughunt-db2037: Word ^c still refused");
    }

    private static void JournalOversizeEntry()
    {
        // 2000 cells x 4000 chars in Cells AND AfterCells passed
        // every per-list cap, wrote a >16MB journal file, and then
        // every later load/append failed — journal permanently dead.
        var entry = new JournalEntry
        {
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                Sheet = "Data", Address = "A1:B2000",
                Cells = Enumerable.Range(0, 2000).Select(i =>
                    new JournalCellSnapshot
                    {
                        Row = i + 1, Col = 1,
                        Value = new string('م', 4000)
                    }).ToList(),
                AfterCells = Enumerable.Range(0, 2000).Select(i =>
                    new JournalCellSnapshot
                    {
                        Row = i + 1, Col = 1,
                        Value = new string('م', 4000)
                    }).ToList()
            }
        };
        ChangeJournalStore.Prepare(entry);
        long chars = (entry.Snapshot.Cells ?? new List<JournalCellSnapshot>())
                .Sum(c => (long)(c.Value ?? "").Length) +
            (entry.Snapshot.AfterCells ?? new List<JournalCellSnapshot>())
                .Sum(c => (long)(c.Value ?? "").Length);
        Check(entry.Snapshot.Truncated && chars <= 1000000,
            "bughunt-db2037: oversize single journal entry truncated",
            "chars=" + chars);
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = Path.Combine(path, part);
            if (File.Exists(path)) return File.ReadAllText(path);
            cwd = Path.GetDirectoryName(cwd);
        }
        return "";
    }

    private static void SourceContracts()
    {
        string wordLane = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityWordLane.cs");
        // Template failure cleanup started at Content.End, leaving
        // an extra blank paragraph the journal could not remove.
        Check(wordLane.Contains("cleanupStart = blank ? 0 : " +
                                "doc.Content.End - 1"),
            "bughunt-db2037: template cleanup starts at final mark");
        // style.modify apply used raw Trim while validation used
        // CleanField: invisible fontName reached COM.
        Check(wordLane.Contains("WordLane.CleanField(") &&
              wordLane.Contains("CapabilityArgs.S(a, \"fontName\", \"\"), \"fontName\", 100, false)"),
            "bughunt-db2037: style.modify font uses CleanField in apply");
    }
}
