using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Database bug-hunt regressions (base 90c480e, cycle 2026-12-24
// 04:37 Kabul): Dari approval forms counted as money, نوع اسعار
// currency undetected, partial excludeValues suppressed cancelled
// exclusion in stock, blank opening_stock blanked derived stock,
// fuel unit dimension not required.
internal static class BughuntDb0437Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(BughuntDb0437Tests).Assembly
                   .GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null) throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
    }

    private static DatabaseSpec ParseJson(string json, string name)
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
        ApprovalStems();
        AsaarCurrency();
        ExcludeUnion();
        BlankOpeningStock();
        FuelUnitsRequired();
        WordFindings();
    }

    private static DbField ChoiceField(params string[] choices)
    {
        return new DbField { Key = "status", Label = "حالت",
            Type = "choice", Choices = new List<string>(choices) };
    }

    private static void ApprovalStems()
    {
        var excluded = AccountingSemantics.ExcludedValuesFor(
            ChoiceField("تأیید‌شده", "ردشده", "در انتظار تأیید"));
        Check(excluded.Contains("ردشده"),
            "bughunt-db0437: ردشده excluded");
        Check(excluded.Contains("در انتظار تأیید"),
            "bughunt-db0437: در انتظار تأیید excluded in approval flow");
        Check(!excluded.Contains("تأیید‌شده"),
            "bughunt-db0437: تأیید‌شده still counts");
        var negated = AccountingSemantics.ExcludedValuesFor(
            ChoiceField("تأیید شده", "تأیید نشده", "در انتظار"));
        Check(negated.Contains("تأیید نشده") &&
              negated.Contains("در انتظار") &&
              !negated.Contains("تأیید شده"),
            "bughunt-db0437: تأیید نشده rejected, pending excluded");
        var plain = AccountingSemantics.ExcludedValuesFor(
            ChoiceField("جدید", "در جریان", "در انتظار"));
        Check(plain.Length == 0,
            "bughunt-db0437: plain order pending still counts");
        var misc = AccountingSemantics.ExcludedValuesFor(
            ChoiceField("تکمیل", "فسخ", "حذف", "refunded", "مردود", "ردیف"));
        Check(misc.Contains("فسخ") && misc.Contains("حذف") &&
              misc.Contains("refunded") && !misc.Contains("مردود") &&
              !misc.Contains("ردیف"),
            "bughunt-db0437: فسخ/حذف/refunded excluded, مردود/ردیف not");
    }

    private static void AsaarCurrency()
    {
        var spec = ParseJson(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"exchange\",\"sheet\":\"صرافی\",\"title\":\"صرافی\",\"fields\":[" +
            "{\"key\":\"customer\",\"label\":\"مشتری\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"arz_type\",\"label\":\"نوع اسعار\",\"type\":\"choice\",\"choices\":[\"افغانی\",\"دالر\",\"کلدار\",\"روپیه\"]}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"customer\":\"احمد\",\"arz_type\":\"دالر\",\"amount\":100}]}]}",
            "bughunt-db0437: sarafi spec parses");
        if (spec == null) return;
        Check(AccountingSemantics.CurrencyField(spec.Entity("exchange")) != null,
            "bughunt-db0437: نوع اسعار detected as currency dimension");
        Check(spec.Summary.Metrics.All(m => m.Aggregate != "sum"),
            "bughunt-db0437: no plain mixed-currency auto sum",
            string.Join(",", spec.Summary.Metrics.Select(m => m.Aggregate)));
        Check(AccountingSemantics.IsCurrencyChoice("روپیه"),
            "bughunt-db0437: روپیه is a currency choice");
    }

    private static string StockSpec(string termExtra)
    {
        return "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1" + termExtra + "}]}}]," +
            "\"rows\":[{\"name\":\"برنج\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"لغو\"]}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":10,\"status\":\"لغو\"}," +
            "{\"good\":\"برنج\",\"qty\":5,\"status\":\"تکمیل\"}]}]}";
    }

    private static void ExcludeUnion()
    {
        // Partial excludeValues must not suppress the لغو default.
        var spec = ParseJson(StockSpec(
            ",\"excludeField\":\"status\",\"excludeValues\":[\"تکمیل\"]"),
            "bughunt-db0437: partial excludeValues spec parses");
        if (spec != null)
        {
            var goods = spec.Entity("goods");
            double value;
            bool ok = DatabaseCompiler.TryEvaluateFormula(spec, goods,
                goods.Field("stock"), goods.Rows[0], out value);
            // opening blank=0; تکمیل excluded by term, لغو by union.
            Check(ok && value == 0,
                "bughunt-db0437: لغو excluded even with partial excludeValues",
                ok ? value.ToString() : "eval failed");
        }
        // Misspelled exclude value is a repair hint, not silent.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(StockSpec(
            ",\"excludeField\":\"status\",\"excludeValues\":[\"لغوو\"]"),
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("excludeValues")),
            "bughunt-db0437: unknown excludeValues entry rejected",
            string.Join("; ", errors));
    }

    private static void BlankOpeningStock()
    {
        var spec = ParseJson(StockSpec(""),
            "bughunt-db0437: blank opening spec parses");
        if (spec == null) return;
        var goods = spec.Entity("goods");
        double value;
        bool ok = DatabaseCompiler.TryEvaluateFormula(spec, goods,
            goods.Field("stock"), goods.Rows[0], out value);
        Check(ok && value == -5,
            "bughunt-db0437: blank opening_stock counts as zero in stock",
            ok ? value.ToString() : "eval failed");
        var plan = DatabaseCompiler.Compile(spec);
        string args = string.Join(" ", plan.Stages.Select(
            st => st.Args.ToString(Newtonsoft.Json.Formatting.None)));
        Check(args.Contains("COUNT(") && args.Contains(",0,"),
            "bughunt-db0437: stock formula treats blank opening as 0");
    }

    private static void FuelUnitsRequired()
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load("fuel_station", new JObject(),
            out errors, TemplateReader);
        Check(spec != null, "bughunt-db0437: fuel template loads",
            string.Join("; ", errors));
        if (spec == null) return;
        foreach (string entity in new[]
                 { "tanks", "pumps", "daily_sales", "credit_sales", "purchases" })
        {
            var field = spec.Entity(entity).Field("unit");
            Check(field != null && field.Required,
                "bughunt-db0437: fuel unit required: " + entity);
        }
    }

    private static void WordFindings()
    {
        // Over-cap replace: count matches, never build after-text.
        var huge = WordReview.SimulateFindReplace(
            new string('a', 500), "a", new string('x', 1000000),
            false, false);
        Check(huge.MatchCount == 500 && !huge.Reversible &&
              huge.AfterText.Length <= 500 &&
              huge.AfterPositions.Count == 0,
            "bughunt-db0437: over-cap replace counted, not materialised");
        // paragraph.write: tab legitimate, bidi spoof refused
        // (source contract: the writer needs Word interop, so it is
        // not in the test assembly).
        string writer = null;
        foreach (string candidate in new[]
                 { "src/OMNIX.Core/Tools/WordParagraphWriter.cs",
                   "../../src/OMNIX.Core/Tools/WordParagraphWriter.cs",
                   "../../../src/OMNIX.Core/Tools/WordParagraphWriter.cs",
                   "../../../../src/OMNIX.Core/Tools/WordParagraphWriter.cs" })
            if (File.Exists(candidate)) { writer = File.ReadAllText(candidate); break; }
        Check(writer != null && writer.Contains("c != '\\t'") &&
              writer.Contains("WordLane.IsBidiSpoof") &&
              WordLane.IsBidiSpoof('\u202A') &&
              WordLane.IsBidiSpoof('\u2066') &&
              !WordLane.IsBidiSpoof('\t'),
            "bughunt-db0437: paragraph.write allows tab, refuses bidi");
        // style.modify is document-wide + irreversible: confirm.
        Check(AgentModePolicy.IsHighRisk(
                ToolNames.ExecuteOfficeCapability,
                "{\"capability\":\"style.modify\",\"args\":{}}"),
            "bughunt-db0437: style.modify confirms in Edit");
        // Journal caps cover markers/citations/WordPara/AfterCells style.
        var entry = new JournalEntry
        {
            Id = new string('i', 500),
            Citations = new List<CellCitation>
            {
                new CellCitation { Sheet = "S", Address = "A1",
                    Label = new string('L', 5000),
                    Explanation = new string('E', 5000) }
            },
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                SheetMarkers = Enumerable.Range(0, 100)
                    .Select(i => new string('m', 500)).ToList(),
                WordParaStyle = new string('s', 5000),
                WordParaFontName = new string('f', 5000),
                AfterCells = new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot { Row = 1, Col = 1,
                        Kind = "text", Value = "v",
                        FontName = new string('g', 5000) }
                }
            }
        };
        ChangeJournalStore.Prepare(entry);
        Check(entry.Id.Length <= 129 &&
              entry.Citations[0].Label.Length <= 401 &&
              entry.Citations[0].Explanation.Length <= 2001 &&
              entry.Snapshot.SheetMarkers.Count == 40 &&
              entry.Snapshot.SheetMarkers[0].Length <= 201 &&
              entry.Snapshot.WordParaStyle.Length <= 401 &&
              entry.Snapshot.WordParaFontName.Length <= 401 &&
              entry.Snapshot.AfterCells[0].FontName.Length <= 401 &&
              entry.Snapshot.Truncated,
            "bughunt-db0437: journal caps cover markers/citations/para");
    }
}
