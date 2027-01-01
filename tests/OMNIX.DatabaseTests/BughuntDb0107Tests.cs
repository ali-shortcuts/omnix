using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Excel/Word/PPT bug-hunt regressions (base fc597c2, cycle
// 2026-12-24 01:07 Kabul): stock aggregates were unit-blind, blank
// optional-zero inputs blanked balances, قرض قبلی never reached the
// summary, blank currency vanished from totals, weak-model spec
// spellings burned repair rounds, journal after-guards were missing.
internal static class BughuntDb0107Tests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(BughuntDb0107Tests).Assembly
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
        Check(spec != null, "bughunt-db0107: template loads " + name,
            string.Join("; ", errors));
        return spec;
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        UnitLockedStock();
        OptionalZeroInputs();
        PriorDebtSummary();
        BlankCurrencyAndAliases();
        WeakModelCoercions();
        JournalGuards();
        AlignZorderGuard();
        UniqueAndRequiredCf();
        SummaryPostconditions();
        WordPptHunterContracts();
        BookmarkNames();
        DropdownEntries();
    }

    // ---- 1. stock aggregates must match the unit dimension ----
    private static void UnitLockedStock()
    {
        var grocery = Load("grocery");
        if (grocery != null)
        {
            var goods = grocery.Entity("goods");
            string formula = DatabaseCompiler.FormulaFor(
                grocery, goods, goods.Field("stock"), 5, 304);
            string unitCol = DatabaseCompiler.ColumnLetter(
                goods.FieldIndex("unit") + 1);
            // Both movement terms carry a unit criterion against the
            // goods row's own unit cell: selling کیلو no longer deducts
            // سیر from stock.
            Check(formula.Contains("$" + unitCol + "5"),
                "bughunt-db0107: grocery stock formula locks unit", formula);
            Check(formula.Split(new[] { "SUMIFS" }, StringSplitOptions.None).Length == 3,
                "bughunt-db0107: grocery stock keeps both movement terms", formula);
        }
        var warehouse = Load("warehouse");
        if (warehouse != null)
        {
            var issue = warehouse.Entities.FirstOrDefault(
                e => e.Field("remaining") != null && e.Field("unit") != null);
            Check(issue != null, "bughunt-db0107: warehouse remaining entity");
            if (issue != null)
            {
                string formula = DatabaseCompiler.FormulaFor(
                    warehouse, issue, issue.Field("remaining"), 5, 304);
                string unitCol = DatabaseCompiler.ColumnLetter(
                    issue.FieldIndex("unit") + 1);
                Check(formula.Contains("$" + unitCol + "5"),
                    "bughunt-db0107: تحویلخانه remaining locks unit", formula);
            }
        }
        var gov = Load("gov_payroll");
        if (gov != null)
        {
            var leave = gov.Entities.FirstOrDefault(
                e => e.Field("remaining") != null && e.Field("leave_type") != null);
            Check(leave != null, "bughunt-db0107: leave entity present");
            if (leave != null)
            {
                string formula = DatabaseCompiler.FormulaFor(
                    gov, leave, leave.Field("remaining"), 5, 304);
                string typeCol = DatabaseCompiler.ColumnLetter(
                    leave.FieldIndex("leave_type") + 1);
                Check(formula.Contains("$" + typeCol + "5"),
                    "bughunt-db0107: مانده رخصتی is per leave type", formula);
            }
        }
        // A hand-written spec may name the extra dimension explicitly;
        // an unknown also-field is a validation error, never ignored.
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"opening\",\"label\":\"اول\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":" +
            "{\"baseField\":\"opening\",\"selfMatchField\":\"name\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1," +
            "\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"nope\"}]}}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"کیلو\",\"سیر\"]}]}]}",
            out var errors);
        Check(bad == null && errors.Any(e => e.Contains("alsoSelfField")),
            "bughunt-db0107: unknown alsoSelfField rejected",
            string.Join("; ", errors));
    }

    // ---- 2. blank paid/discount/stone = zero, not blank balance ----
    private static void OptionalZeroInputs()
    {
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"paid\",\"label\":\"پرداخت‌شده (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"discount\",\"label\":\"تخفیف (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"balance\",\"label\":\"باقی‌مانده (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{total}-{discount}-{paid}\",\"total\":true}]," +
            "\"rows\":[{\"total\":1000}]}]}",
            "bughunt-db0107: optional-zero spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        string formula = DatabaseCompiler.FormulaFor(
            spec, sales, sales.Field("balance"), 5, 104);
        // Guard counts only the required input (total); paid/discount
        // compile as IF(COUNT(cell)=0,0,cell).
        string totalCol = DatabaseCompiler.ColumnLetter(sales.FieldIndex("total") + 1);
        string paidCol = DatabaseCompiler.ColumnLetter(sales.FieldIndex("paid") + 1);
        string discCol = DatabaseCompiler.ColumnLetter(sales.FieldIndex("discount") + 1);
        Check(formula.Contains("COUNT($" + totalCol + "5)<1"),
            "bughunt-db0107: balance guard needs only total", formula);
        Check(formula.Contains("IF(COUNT($" + paidCol + "5)=0,0,$" + paidCol + "5)") &&
              formula.Contains("IF(COUNT($" + discCol + "5)=0,0,$" + discCol + "5)"),
            "bughunt-db0107: blank paid/discount read as zero", formula);
        // Expected-value postcondition agrees: 1000 - 0 - 0.
        var plan = DatabaseCompiler.Compile(spec);
        var create = plan.Stages.First(s => s.Id == "db-create-sales");
        Check(create.Checks != null && create.Checks.Any(c =>
                (string)c["kind"] == "formula" &&
                Math.Abs((double)c["value"] - 1000) < 0.001),
            "bughunt-db0107: balance expected value with blank paid",
            create.Checks == null ? "no checks" : create.Checks.ToString());
        // A non-optional input still blanks the formula.
        var strict = Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"gross_weight\",\"label\":\"وزن ناخالص (گرام)\",\"type\":\"number\"}," +
            "{\"key\":\"stone_weight\",\"label\":\"وزن سنگ (گرام)\",\"type\":\"number\"}," +
            "{\"key\":\"net_weight\",\"label\":\"وزن خالص (گرام)\",\"type\":\"formula\"," +
            "\"formula\":\"{gross_weight}-{stone_weight}\"}],\"rows\":[]}]}",
            "bughunt-db0107: gold weight spec parses");
        if (strict != null)
        {
            var items = strict.Entity("items");
            string net = DatabaseCompiler.FormulaFor(
                strict, items, items.Field("net_weight"), 5, 104);
            string grossCol = DatabaseCompiler.ColumnLetter(
                items.FieldIndex("gross_weight") + 1);
            string stoneCol = DatabaseCompiler.ColumnLetter(
                items.FieldIndex("stone_weight") + 1);
            Check(net.Contains("COUNT($" + grossCol + "5)<1") &&
                  net.Contains("IF(COUNT($" + stoneCol + "5)=0,0,$" + stoneCol + "5)"),
                "bughunt-db0107: blank stone weight reads as zero", net);
        }
    }

    // ---- 3. قرض قبلی / قرض ما reach every template summary ----
    private static void PriorDebtSummary()
    {
        foreach (string name in new[]
                 { "grocery", "pharmacy", "restaurant", "fuel_station",
                   "gold_shop", "mobile_shop" })
        {
            var spec = Load(name);
            if (spec == null) continue;
            bool hasPrior = spec.Entities.Any(e => e.Field("previous_debt") != null);
            if (hasPrior)
                Check(spec.Summary.Metrics.Any(m =>
                        m.Aggregate == "sum" && m.Field == "previous_debt"),
                    "bughunt-db0107: " + name + " summary includes قرض قبلی",
                    string.Join(",", spec.Summary.Metrics.Select(m => m.Label)));
            bool hasOur = spec.Entities.Any(e => e.Field("our_debt") != null);
            if (hasOur)
                Check(spec.Summary.Metrics.Any(m =>
                        m.Aggregate == "sum" && m.Field == "our_debt"),
                    "bughunt-db0107: " + name + " summary includes قرض ما",
                    string.Join(",", spec.Summary.Metrics.Select(m => m.Label)));
        }
    }

    // ---- 4. blank currency row + currency alias detection ----
    private static void BlankCurrencyAndAliases()
    {
        var spec = Parse(
            "{\"title\":\"پرداخت\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"payments\",\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دلار\"]}]," +
            "\"rows\":[{\"amount\":100,\"currency\":\"افغانی\"}," +
            "{\"amount\":50,\"currency\":\"دلار\"},{\"amount\":25}]}]}",
            "bughunt-db0107: alias currency spec parses");
        if (spec == null) return;
        var pay = spec.Entity("payments");
        Check(AccountingSemantics.CurrencyField(pay) != null,
            "bughunt-db0107: دلار alias detected as currency");
        // Auto summary: one row per currency PLUS a blank-currency row,
        // so the 25 with no واحد پول is visible, never vanished.
        Check(spec.Summary.Metrics.Any(m => m.Label.Contains("خالی")),
            "bughunt-db0107: blank-currency summary row exists",
            string.Join(",", spec.Summary.Metrics.Select(m => m.Label)));
        var plan = DatabaseCompiler.Compile(spec);
        string allArgs = string.Join("\n", plan.Stages.Select(
            s => s.Args == null ? "" : s.Args.ToString()));
        Check(allArgs.Contains("واحد پول خالی"),
            "bughunt-db0107: compiled plan shows blank-currency total");
        // دالر آمریکا (contains) also detects.
        var spec2 = Parse(
            "{\"title\":\"پرداخت\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"payments\",\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر آمریکا\"]}],\"rows\":[]}]}",
            "bughunt-db0107: دالر آمریکا spec parses");
        if (spec2 != null)
            Check(AccountingSemantics.CurrencyField(spec2.Entity("payments")) != null,
                "bughunt-db0107: دالر آمریکا detected as currency");
    }

    // ---- 5. weak-model spellings coerce instead of repair rounds ----
    private static void WeakModelCoercions()
    {
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"decimal\"}," +
            "{\"key\":\"rate\",\"label\":\"نرخ (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"={qty}×{rate}\",\"total\":true}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"dropdown\"," +
            "\"choices\":[\"کیلو\",\"سیر\"]}," +
            "{\"key\":\"date\",\"label\":\"تاریخ\",\"type\":\"jalali_date\"}]," +
            "\"rows\":[{\"qty\":\"۲\",\"rate\":\"450\",\"unit\":\"کیلو\"," +
            "\"date\":\"1403/07/15\"}]}]}",
            "bughunt-db0107: weak-model spec coerces");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        Check(sales.Field("qty").Type == "number" &&
              sales.Field("unit").Type == "choice" &&
              sales.Field("date").Type == "jalali-date",
            "bughunt-db0107: type aliases normalized");
        Check(sales.Rows[0]["qty"].Type == JTokenType.Integer &&
              (long)sales.Rows[0]["qty"] == 2 &&
              (long)sales.Rows[0]["rate"] == 450,
            "bughunt-db0107: numeric strings coerced (Persian digits too)",
            sales.Rows[0].ToString());
        string formula = DatabaseCompiler.FormulaFor(
            spec, sales, sales.Field("total"), 5, 104);
        string qtyCol = DatabaseCompiler.ColumnLetter(sales.FieldIndex("qty") + 1);
        string rateCol = DatabaseCompiler.ColumnLetter(sales.FieldIndex("rate") + 1);
        Check(formula.StartsWith("=IF(COUNT(") &&
              formula.Contains("$" + qtyCol + "5*$" + rateCol + "5"),
            "bughunt-db0107: leading = and × normalized in formula", formula);
        // A non-numeric string still fails honestly.
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"qty\":\"دو\"}]}]}", out var errors);
        Check(bad == null, "bughunt-db0107: word-number sample still rejected",
            string.Join("; ", errors));
    }

    // ---- 6. journal honesty guards ----
    private static void JournalGuards()
    {
        // New-slide revert needs the stamped stable id: index/title
        // fallback can delete a slide OMNIX did not create.
        var slideEntry = new JournalEntry
        {
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\docs\deck.pptx"),
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointNewSlide,
                SlideIndex = 3, SlideId = 0
            }
        };
        Check(!slideEntry.Reversible,
            "bughunt-db0107: new-slide without SlideId not reversible");
        slideEntry.Snapshot.SlideId = 256;
        slideEntry.Snapshot.PptCreatedContentHash = "abc"; // db0507
        Check(slideEntry.Reversible,
            "bughunt-db0107: new-slide with SlideId reversible");
        // Partial ExcelRange without an after-state cannot prove what
        // landed; restoring before-cells could erase later user edits.
        var partial = new JournalSnapshot
        {
            Kind = JournalRevertKind.ExcelRange, Sheet = "فروش",
            Address = "A1",
            Cells = new List<JournalCellSnapshot>
            {
                new JournalCellSnapshot { Row = 1, Col = 1, Kind = "empty" }
            }
        }.ForPartialFailure();
        Check(partial.Truncated,
            "bughunt-db0107: partial ExcelRange without after-state evidence-only");
        // With stamped after-cells the partial revert is guarded.
        var guarded = new JournalSnapshot
        {
            Kind = JournalRevertKind.ExcelRange, Sheet = "فروش",
            Address = "A1",
            Cells = new List<JournalCellSnapshot>
            {
                new JournalCellSnapshot { Row = 1, Col = 1, Kind = "empty" }
            },
            AfterCells = new List<JournalCellSnapshot>
            {
                new JournalCellSnapshot
                    { Row = 1, Col = 1, Kind = "number", Value = "999" }
            }
        }.ForPartialFailure();
        Check(!guarded.Truncated && guarded.AfterCells != null,
            "bughunt-db0107: partial ExcelRange with after-state stays guarded");
        // Live-vs-after/before decision: user edit (555) refuses,
        // landed after (999) and untouched before (empty) allow.
        var before = new List<JournalCellSnapshot>
        {
            new JournalCellSnapshot { Row = 1, Col = 1, Kind = "empty" }
        };
        var after = new List<JournalCellSnapshot>
        {
            new JournalCellSnapshot { Row = 1, Col = 1, Kind = "number", Value = "999" }
        };
        Check(JournalSnapshot.ExcelRangeGuardAllows(before, after,
                new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot
                        { Row = 1, Col = 1, Kind = "number", Value = "999" }
                }),
            "bughunt-db0107: Excel guard allows landed after-state");
        Check(JournalSnapshot.ExcelRangeGuardAllows(before, after,
                new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot { Row = 1, Col = 1, Kind = "empty" }
                }),
            "bughunt-db0107: Excel guard allows untouched before-state");
        Check(!JournalSnapshot.ExcelRangeGuardAllows(before, after,
                new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot
                        { Row = 1, Col = 1, Kind = "number", Value = "555" }
                }),
            "bughunt-db0107: Excel guard refuses later user edit");
    }

    // ---- 7. align/zorder guard is exact, not merely "differs" ----
    private static void AlignZorderGuard()
    {
        var before = new JournalPptShapeState { Left = 100, ZOrderPosition = 2 };
        var after = new JournalPptShapeState { Left = 0, ZOrderPosition = 2 };
        var landed = new JournalPptShapeState { Left = 0, ZOrderPosition = 2 };
        var userMoved = new JournalPptShapeState { Left = 500, ZOrderPosition = 2 };
        Check(PowerPointFidelity.GuardMatchesShape(
                landed, before, after, new[] { "Left" }, "shape.align"),
            "bughunt-db0107: align guard accepts stamped landing value");
        Check(!PowerPointFidelity.GuardMatchesShape(
                userMoved, before, after, new[] { "Left" }, "shape.align"),
            "bughunt-db0107: align guard refuses later user move");
        // No-op align (already left): after == before, guard passes so
        // Reject is a harmless restore instead of always refusing.
        var noopAfter = new JournalPptShapeState { Left = 100, ZOrderPosition = 2 };
        Check(PowerPointFidelity.GuardMatchesShape(
                before, before, noopAfter, new[] { "Left" }, "shape.align"),
            "bughunt-db0107: no-op align guard passes");
    }

    // ---- 8. IMEI duplicates + required blanks + low stock CF ----
    private static void UniqueAndRequiredCf()
    {
        var mobile = Load("mobile_shop");
        if (mobile != null)
        {
            var plan = DatabaseCompiler.Compile(mobile);
            string allArgs = string.Join("\n", plan.Stages.Select(
                s => s.Args == null ? "" : s.Args.ToString()));
            Check(allArgs.Contains("COUNTIF") && allArgs.Contains("imei") ||
                  plan.Stages.Any(s => s.Id.Contains("unique")),
                "bughunt-db0107: duplicate IMEI conditional formatting stage",
                string.Join(",", plan.Stages.Select(s => s.Id)));
        }
        var grocery = Load("grocery");
        if (grocery != null)
        {
            var plan = DatabaseCompiler.Compile(grocery);
            Check(plan.Stages.Any(s => s.Id.Contains("low-stock") ||
                                       s.Id.Contains("low_stock")),
                "bughunt-db0107: low-stock conditional formatting stage",
                string.Join(",", plan.Stages.Select(s => s.Id)));
            Check(plan.Stages.Any(s => s.Id.StartsWith("db-req-")),
                "bughunt-db0107: required-blank conditional formatting stage",
                string.Join(",", plan.Stages.Select(s => s.Id)));
        }
    }

    // ---- 10. bookmark names validated before any delete ----
    private static void BookmarkNames()
    {
        Check(OMNIX.Core.Security.OfficeWriteSafety
                .ValidateBookmarkName("Intro_1") == "Intro_1",
            "bughunt-db0107: valid bookmark name accepted");
        foreach (string bad in new[]
                 { "", "1bad", "bad name", "bad-name",
                   new string('a', 41) })
        {
            bool threw = false;
            try
            {
                OMNIX.Core.Security.OfficeWriteSafety
                    .ValidateBookmarkName(bad);
            }
            catch (ArgumentException) { threw = true; }
            Check(threw,
                "bughunt-db0107: invalid bookmark name rejected <" +
                bad + ">");
        }
    }

    // ---- 11. Word dropdown Value-vs-Text resolution ----
    private static void DropdownEntries()
    {
        var texts = new List<string> { "Afghanistan", "Iran" };
        var values = new List<string> { "AF", "IR" };
        Check(WordLane.ResolveDropdownEntry(texts, values, "Iran") == 1,
            "bughunt-db0107: dropdown matches display text");
        Check(WordLane.ResolveDropdownEntry(texts, values, "AF") == 0,
            "bughunt-db0107: dropdown matches stored value");
        bool threw = false;
        try { WordLane.ResolveDropdownEntry(texts, values, "Pakistan"); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "bughunt-db0107: dropdown refuses unlisted value");
        threw = false;
        try
        {
            WordLane.ResolveDropdownEntry(
                new List<string> { "Yes", "Yes" },
                new List<string> { "1", "2" }, "Yes");
        }
        catch (InvalidOperationException) { threw = true; }
        Check(threw, "bughunt-db0107: dropdown refuses duplicate match");
    }

    // ---- 9. summary metrics carry formula postconditions ----
    private static void SummaryPostconditions()
    {
        var grocery = Load("grocery");
        if (grocery == null) return;
        var plan = DatabaseCompiler.Compile(grocery);
        var summary = plan.Stages.FirstOrDefault(
            s => s.Id.StartsWith("db-summary"));
        Check(summary != null, "bughunt-db0107: summary stage exists");
        if (summary == null) return;
        Check(summary.Checks != null && summary.Checks.Any(c =>
                (string)c["kind"] == "formula"),
            "bughunt-db0107: summary metrics have formula checks",
            summary.Checks == null ? "no checks" : summary.Checks.ToString());
    }

    // ---- 10. Word/PPT hunter contracts (COM paths, source-level) ----
    private static void WordPptHunterContracts()
    {
        string cwd = Directory.GetCurrentDirectory();
        if (!File.Exists(Path.Combine(cwd, "OMNIX.sln"))) return;
        Func<string, string> read = rel =>
        {
            string path = Path.Combine(cwd,
                rel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) ? File.ReadAllText(path) : "";
        };
        string engine = read(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string ext = read(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        string media = read(
            "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs");
        string ppt = read(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        string word = read("src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(engine.Contains(
                "orientation must be portrait or landscape") &&
            engine.Contains("mode must be content, window or fixed") &&
            engine.Contains("type must be nextPage"),
            "bughunt-db0107: word enum typos refuse, not opposite");
        Check(engine.Contains(
                "Selection is not inside a single table row") &&
            engine.Contains(
                "Selection is not inside a single table column"),
            "bughunt-db0107: add_row/column exactly-one guard");
        Check(engine.Contains("sh.Line.Visible="),
            "bughunt-db0107: shape.format line colour made visible");
        Check(ext.Contains("Merge needs at least two cells") &&
            ext.Contains("already exists; later set/delete") &&
            ext.Contains("alignment must be left, center, right or justify"),
            "bughunt-db0107: merge/cc-duplicate/alignment guards");
        Check(ext.IndexOf("if(doc.Comments.Count>10000)",
                StringComparison.Ordinal) >= 0 &&
            ext.IndexOf("if(seq.Count>10000)",
                StringComparison.Ordinal) >= 0,
            "bughunt-db0107: delete-all sweeps pre-count before deleting");
        Check(media.Contains("CapabilityArgs.B(a, \"bold\")") &&
            media.IndexOf("float? duration",
                StringComparison.Ordinal) >= 0,
            "bughunt-db0107: style.create/transition validate first");
        Check(ppt.Contains("No-fill before state has no colour") &&
            ppt.Contains("Only rewrite cells whose text actually"),
            "bughunt-db0107: ppt no-fill revert + table text guard");
        Check(word.Contains("HasWordParaState") &&
            word.Contains("range.Fields.Count > 0"),
            "bughunt-db0107: paragraph.write format snapshot + structure guard");
    }
}
