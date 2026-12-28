using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 1b59cf0 + salvaged
// 22:37 work, cycle 2026-12-24 23:07 Kabul): literal "<>" criteria
// inverted, qualified currencies collapsed, {amount}/2 not money,
// substring unit/currency false positives, 9-entity compose slice,
// constant zero denominator, journal reload cache-before-success.
internal static class BughuntDb2307Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        LiteralCriteria();
        QualifiedCurrencies();
        ConstantDivisionMoney();
        DetectorFalsePositives();
        ComposeCap();
        ZeroDenominator();
        JournalReloadRetry();
        RevertGuardRetry();
        FlattenedArgsTargeting();
        ScriptDesignUnrestorable();
        CommentPin();
        JournalCapUpdateState();
        WordCellDefaults();
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static string MoneySpec(string currencyChoices, string rows,
        string extraFields = "")
    {
        return "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\",\"choices\":[" +
            currencyChoices + "]}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}" +
            extraFields + "]," +
            "\"rows\":[" + rows + "]}]}";
    }

    private static void LiteralCriteria()
    {
        // A literal choice "<>30" was read as the internal exclusion
        // operator: SUMIFS(status,"<>30") sums every OTHER row.
        string literal = FormulaCatalog.SumIfs("فروش", "C", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("B", "<>30")
            });
        Check(literal.Contains("SUMPRODUCT") && literal.Contains("=\"<>30\""),
            "bughunt-db2307: literal <>30 criteria stays literal",
            literal);
        string excluded = FormulaCatalog.SumIfs("فروش", "C", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("B",
                    FormulaCatalog.Exclude("لغو"))
            });
        Check(excluded.Contains("\"<>لغو\""),
            "bughunt-db2307: Exclude() still excludes", excluded);
        string average = FormulaCatalog.AverageIfs("فروش", "C", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("B", "<>30"),
                new KeyValuePair<string, string>("D",
                    FormulaCatalog.Exclude("لغو"))
            });
        Check(average.Contains("=\"<>30\"") &&
              average.Contains("<>\"لغو\"") &&
              average.Contains("=\"<>30\""),
            "bughunt-db2307: average guard literal vs exclusion",
            average);
        // End to end: explicit sumif metric on the literal choice.
        var spec = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"choices\":[\"<>30\",\"تکمیل\"]}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"status\":\"<>30\",\"amount\":7}," +
            "{\"status\":\"تکمیل\",\"amount\":100}]}]," +
            "\"summary\":{\"metrics\":[{\"label\":\"خاص\",\"entity\":\"sales\"," +
            "\"field\":\"status\",\"criteria\":\"<>30\",\"sumField\":\"amount\"," +
            "\"aggregate\":\"sumif\"}]}}",
            "bughunt-db2307: literal-criteria spec parses");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            var stage = plan.Stages.FirstOrDefault(
                s => s.Id == "db-summary");
            string formula = stage == null ? ""
                : (string)((JArray)stage.Args["rows"])[0][1]["formula"];
            Check(formula != null && formula.Contains("=\"<>30\""),
                "bughunt-db2307: summary sumif literal <>30", formula);
        }
    }

    private static void QualifiedCurrencies()
    {
        // دالر امریکایی / دالر کانادایی both mapped to USD, so the
        // synonym exemption collapsed two currencies into one total.
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                  "دالر کانادایی").SequenceEqual(new[] { "CAD" }) &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "دالر امریکایی").SequenceEqual(new[] { "USD" }) &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "روپیه هندی").SequenceEqual(new[] { "INR" }) &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "روپیه پاکستانی").SequenceEqual(new[] { "PKR" }),
            "bughunt-db2307: qualified currencies are distinct codes");
        var spec = Parse(MoneySpec(
            "\"دالر امریکایی\",\"دالر کانادایی\"",
            "{\"currency\":\"دالر امریکایی\",\"amount\":100}," +
            "{\"currency\":\"دالر کانادایی\",\"amount\":100}"),
            "bughunt-db2307: US/Canadian dollar spec parses");
        if (spec != null)
        {
            var entity = spec.Entity("sales");
            Check(AccountingSemantics.CurrencyField(entity) != null,
                "bughunt-db2307: US/Canadian dollar is a dimension");
            var metrics = spec.Summary == null
                ? new List<DbMetric>() : spec.Summary.Metrics;
            Check(metrics.Count(m => m.Aggregate == "sumif") >= 2,
                "bughunt-db2307: US/Canadian totals split per currency",
                string.Join(",", metrics.Select(
                    m => m.Aggregate + ":" + m.Criteria)));
        }
    }

    private static void ConstantDivisionMoney()
    {
        // {amount}/2 was not money (any "/" excluded) while
        // {amount}*0.5 was: mixed currencies summed in one total.
        var spec = Parse(MoneySpec("\"افغانی\",\"دالر\"",
            "{\"currency\":\"افغانی\",\"amount\":100}," +
            "{\"currency\":\"دالر\",\"amount\":10}",
            ",{\"key\":\"half\",\"label\":\"نیم مبلغ\",\"type\":\"formula\"," +
            "\"formula\":\"{amount}/2\",\"total\":true}," +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
            "{\"key\":\"rate\",\"label\":\"نرخ\",\"type\":\"formula\"," +
            "\"formula\":\"{amount}/{qty}\",\"total\":true}"),
            "bughunt-db2307: constant-division spec parses");
        if (spec == null) return;
        var entity = spec.Entity("sales");
        Check(AccountingSemantics.IsMoneyLike(entity,
                  entity.Field("half")),
            "bughunt-db2307: {amount}/2 is money");
        Check(!AccountingSemantics.IsMoneyLike(entity,
                  entity.Field("rate")),
            "bughunt-db2307: {amount}/{qty} rate is not money");
        var metrics = spec.Summary == null
            ? new List<DbMetric>() : spec.Summary.Metrics;
        Check(metrics.Any(m => m.Aggregate == "sumif" &&
                  m.SumField == "half") &&
              !metrics.Any(m => m.Aggregate == "sum" &&
                  m.Field == "half"),
            "bughunt-db2307: half totals split per currency",
            string.Join(",", metrics.Select(
                m => m.Aggregate + ":" + (m.SumField ?? m.Field))));
    }

    private static void DetectorFalsePositives()
    {
        // Substring detectors: کارتن contains تن, کیلوگرام contains
        // کیلو+گرام, Material contains rial, سریال contains ریال.
        Check(AccountingSemantics.MixedUnitsInLabel(
                  "مقدار (کارتن)").Length == 1 &&
              AccountingSemantics.MixedUnitsInLabel(
                  "مقدار (کیلوگرام)").Length == 1 &&
              AccountingSemantics.MixedUnitsInLabel(
                  "مقدار (لیتر/کیلو)").Length == 2 &&
              AccountingSemantics.MixedUnitsInLabel(
                  "متن تعداد").Length == 0,
            "bughunt-db2307: single-unit labels are not mixed",
            string.Join(",", AccountingSemantics.MixedUnitsInLabel(
                "مقدار (کارتن)")));
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                  "Material qty").Length == 0 &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "European qty").Length == 0 &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "سریال نمبر").Length == 0 &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "نرخ (ریال)").Length == 1,
            "bughunt-db2307: Material/European/سریال name no currency");
        var spec = Parse(
            "{\"title\":\"انبار\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"stock\",\"sheet\":\"موجودی\",\"title\":\"موجودی\",\"fields\":[" +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار (کارتن)\",\"type\":\"number\",\"total\":true}]," +
            "\"rows\":[{\"item\":\"الف\",\"qty\":3}]}]}",
            "bughunt-db2307: carton-total spec parses");
        Check(spec != null,
            "bughunt-db2307: carton total not rejected as mixed units");
    }

    private static void ComposeCap()
    {
        // Select taught 9 primitives; the parser caps entities at
        // 8, so following the slice exactly was a guaranteed error.
        var selected = CompositionPrimitives.Select(
            "sale purchase rental order delivery repair appointment");
        Check(selected.Count <= DatabaseSpecParser.MaxEntities,
            "bughunt-db2307: compose selection fits entity cap",
            selected.Count + ": " +
            string.Join(",", selected.Select(p => p.Id)));
        var json = CompositionPrimitives.ComposeSpecJson(
            "دیتابیس", "fa", selected.Select(p => p.Id));
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json.ToString(), out errors);
        Check(spec != null,
            "bughunt-db2307: taught compose spec parses",
            string.Join("; ", errors));
        // Worked-example digits keyword selection missed must survive
        // the key-only budget tier (vehicle/inventory for a workshop).
        string slice = CompositionPrimitives.RenderSlice(
            "ورکشاپ ترمیم repair workshop دیتابیس بساز", true);
        Check(slice.Length <= 2600 && slice.Contains("vehicle") &&
              slice.Contains("inventory"),
            "bughunt-db2307: slice examples keep domain digits",
            "len=" + slice.Length + " selected=" + string.Join(",",
                CompositionPrimitives.Select(
                    "ورکشاپ ترمیم repair workshop دیتابیس بساز")
                    .Select(p => p.Id)));
    }

    private static void ZeroDenominator()
    {
        // {fee}/0 built "successfully": IFERROR blanked every row
        // and the total reported 0.
        foreach (string formula in new[]
            { "{fee}/0", "{fee}/(2-2)", "{fee}/({fee}-{fee})",
              "{fee}/-0.0" })
        {
            List<string> errors;
            var spec = DatabaseSpecParser.Parse(
                ZeroSpec(formula), out errors);
            Check(spec == null && errors.Any(
                      e => e.Contains("zero")),
                "bughunt-db2307: constant zero denominator refused " +
                formula, string.Join("; ", errors));
        }
        var ok = Parse(ZeroSpec("{fee}/{qty}"),
            "bughunt-db2307: field denominator still parses");
        Check(ok != null,
            "bughunt-db2307: data-dependent denominator allowed");
    }

    private static string ZeroSpec(string formula)
    {
        return "{\"title\":\"فیس\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"fees\",\"sheet\":\"فیس\",\"title\":\"فیس\",\"fields\":[" +
            "{\"key\":\"fee\",\"label\":\"فیس (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
            "{\"key\":\"balance\",\"label\":\"باقی‌مانده\",\"type\":\"formula\"," +
            "\"formula\":\"" + formula + "\",\"total\":true}]," +
            "\"rows\":[{\"fee\":12000,\"qty\":2}]}]}";
    }

    private static void JournalReloadRetry()
    {
        // The reload cache was set before Load(): a corrupt/
        // undecryptable journal (Load throws) meant pending
        // entries were never re-offered in that pane again, even
        // after the file was repaired. Source contract (UI/COM).
        string ui = Source("src", "OMNIX.Core", "Ui",
            "WorkspaceController.cs");
        int load = ui.IndexOf("ChangeJournalStore.Default.Load()",
            StringComparison.Ordinal);
        int cache = ui.IndexOf("_journalLoadedForPath = documentPath",
            StringComparison.Ordinal);
        Check(load >= 0 && cache > load,
            "bughunt-db2307: journal reload caches only after load");
    }

    private static void RevertGuardRetry()
    {
        // Partial revert already restored the before-state, then a
        // later step failed: retry must not refuse forever.
        var shapeBefore = new JournalPptShapeState { Left = 10 };
        var shapeAfter = new JournalPptShapeState { Left = 100 };
        var fields = new List<string> { "Left" };
        Check(PowerPointFidelity.GuardMatchesShape(
                  shapeBefore, shapeBefore, shapeAfter, fields,
                  "shape.position") &&
              PowerPointFidelity.GuardMatchesShape(
                  shapeAfter, shapeBefore, shapeAfter, fields,
                  "shape.position") &&
              !PowerPointFidelity.GuardMatchesShape(
                  new JournalPptShapeState { Left = 55 },
                  shapeBefore, shapeAfter, fields, "shape.position"),
            "bughunt-db2307: shape guard before-or-after, third refused");
        var slideBefore = new JournalPptSlideState { Hidden = 0 };
        var slideAfter = new JournalPptSlideState { Hidden = 1 };
        var slideFields = new List<string> { "Hidden" };
        Check(PowerPointFidelity.GuardMatchesSlide(
                  slideBefore, slideBefore, slideAfter, slideFields) &&
              !PowerPointFidelity.GuardMatchesSlide(
                  new JournalPptSlideState { Hidden = -1 },
                  slideBefore, slideAfter, slideFields),
            "bughunt-db2307: slide guard before-or-after");
        var tableBefore = new JournalPptTableState
        {
            Rows = 1, Columns = 1,
            CellTexts = new List<string> { "old" }
        };
        var tableAfter = new JournalPptTableState
        {
            Rows = 1, Columns = 1,
            CellTexts = new List<string> { "new" }
        };
        var tableThird = new JournalPptTableState
        {
            Rows = 1, Columns = 1,
            CellTexts = new List<string> { "user" }
        };
        Check(PowerPointFidelity.GuardMatchesTable(
                  tableBefore, tableBefore, tableAfter) &&
              !PowerPointFidelity.GuardMatchesTable(
                  tableThird, tableBefore, tableAfter),
            "bughunt-db2307: table guard before-or-after");
    }

    private static void FlattenedArgsTargeting()
    {
        // Flattened root args are not executed by the engine
        // (apply defaults to slide 1): preview/targeting must not
        // label slide 3.
        var flat = WriteTargeting.Derive("PowerPoint",
            ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"slide.delete\",\"slide\":3}");
        Check(flat.Label != "Slide 3",
            "bughunt-db2307: flattened PPT args do not label slide 3",
            flat.Label);
        var wrapped = WriteTargeting.Derive("PowerPoint",
            ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"slide.delete\",\"args\":{\"slide\":3}}");
        Check(wrapped.Label == "Slide 3",
            "bughunt-db2307: wrapped PPT args still label slide 3",
            wrapped.Label);
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(!ppt.Contains("as Newtonsoft.Json.Linq.JObject ?? root"),
            "bughunt-db2307: PPT snapshot requires args wrapper");
    }

    private static void ScriptDesignUnrestorable()
    {
        Check(PowerPointFidelity.AlignmentForScript(6, true) == 6 &&
              PowerPointFidelity.AlignmentForScript(7, false) == 7,
            "bughunt-db2307: justify-low/thai-distribute preserved");
        var mixed = new JournalPptShapeState
        {
            Alignment = 0, TextDirection = -1,
            FontName = null, FontNameComplexScript = null
        };
        var known = new JournalPptShapeState
        {
            Alignment = 1, TextDirection = 0,
            FontName = "Calibri", FontNameComplexScript = "Calibri"
        };
        Check(PowerPointFidelity.TextDesignUnrestorable(mixed, true) &&
              !PowerPointFidelity.TextDesignUnrestorable(known, true),
            "bughunt-db2307: mixed/unknown format evidence-only");
    }

    private static void CommentPin()
    {
        // Author-only guard passed a shifted comment by the same
        // author; the preview pin (author+full-text hash) must not.
        var args = JObject.Parse(
            "{\"index\":2,\"expectedAuthor\":\"Ali\"}");
        args["_expectedCommentHash"] =
            WordLane.CommentPinHash("Ali", "approved budget");
        bool shiftedPassed = true;
        try
        {
            WordLane.CheckCommentGuard(args, "Ali", "do not delete");
        }
        catch { shiftedPassed = false; }
        bool exactPassed = true;
        try
        {
            WordLane.CheckCommentGuard(args, "Ali", "approved budget");
        }
        catch { exactPassed = false; }
        Check(!shiftedPassed && exactPassed,
            "bughunt-db2307: comment pin refuses shifted comment");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        Check(engine.Contains("_expectedCommentHash") &&
              engine.Contains("_expectedCommentCount"),
            "bughunt-db2307: comment preview pins identity+count");
    }

    private static void JournalCapUpdateState()
    {
        string path = Path.Combine(Path.GetTempPath(),
            "omnix-db2307-" + Guid.NewGuid().ToString("N") + ".dat");
        try
        {
            var store = new ChangeJournalStore(path);
            for (int i = 0; i < ChangeJournalStore.MaxEntries; i++)
                store.Append(new JournalEntry
                {
                    Id = "p" + i, Host = "Word",
                    State = JournalState.PendingReview,
                    TimestampUtc = DateTime.UtcNow
                });
            bool updated = store.UpdateState(new JournalEntry
            {
                Id = "overflow", Host = "Word",
                State = JournalState.PendingReview,
                TimestampUtc = DateTime.UtcNow
            });
            Check(!updated &&
                  store.Load().Count <= ChangeJournalStore.MaxEntries,
                "bughunt-db2307: UpdateState cannot bypass entry cap",
                "updated=" + updated + " count=" + store.Load().Count);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static void WordCellDefaults()
    {
        // Missing row/column: apply writes R1C1, snapshot must
        // capture R1C1 (source contract, COM-bound).
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("else row = 1;") &&
              word.Contains("else column = 1;"),
            "bughunt-db2307: Word cell snapshot defaults row/column");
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
            cwd = Directory.GetParent(cwd) == null
                ? null : Directory.GetParent(cwd).FullName;
        }
        return "";
    }
}
