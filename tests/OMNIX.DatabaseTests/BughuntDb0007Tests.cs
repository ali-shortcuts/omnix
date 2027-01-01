using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 49cf025, cycle 2026-12-24
// 00:07 Kabul): quantity totals summed across measurement units
// (کیلو+کارتن, لیتر+کیلو) in totals rows, auto summary and explicit
// metrics; journal snapshot string fields escaped the size caps.
internal static class BughuntDb0007Tests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(BughuntDb0007Tests).Assembly
                   .GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null) throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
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
        UnitTotals();
        UnitMetricRejection();
        MixedUnitLabelNeedsColumn();
        TemplatesPerUnit();
        JournalSnapshotCaps();
        ExcelJournalPolicy();
        AllTemplatesStillBuild();
        SingleCurrencyFormats();
        WordEnumWhitelists();
    }

    private const string ShopSpec =
        "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
        "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
        "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"text\"}," +
        "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
        "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\"," +
        "\"choices\":[\"کیلو\",\"کارتن\"]}," +
        "{\"key\":\"rate\",\"label\":\"نرخ فی واحد (افغانی)\",\"type\":\"money\"}," +
        "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\"," +
        "\"formula\":\"{qty}*{rate}\",\"total\":true}," +
        "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
        "\"choices\":[\"تکمیل\",\"لغو\"]}],\"rows\":[" +
        "{\"item\":\"چای\",\"qty\":2,\"unit\":\"کیلو\",\"rate\":450,\"status\":\"تکمیل\"}," +
        "{\"item\":\"روغن\",\"qty\":3,\"unit\":\"کارتن\",\"rate\":2700,\"status\":\"تکمیل\"}," +
        "{\"item\":\"برنج\",\"qty\":5,\"unit\":\"کیلو\",\"rate\":100,\"status\":\"لغو\"}]}]}";

    private static void UnitTotals()
    {
        var spec = Parse(ShopSpec, "bughunt-db0007: shop spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        Check(AccountingSemantics.UnitField(sales) != null &&
              AccountingSemantics.UnitField(sales).Key == "unit",
            "bughunt-db0007: unit choice field detected");
        Check(AccountingSemantics.IsQuantityLike(sales, sales.Field("qty")) &&
              !AccountingSemantics.IsQuantityLike(sales, sales.Field("total")),
            "bughunt-db0007: qty is quantity-like, money total is not");
        // Auto summary: one sumif per unit plus the blank-unit row
        // (db0107), never a combined qty sum.
        Check(spec.Summary.Metrics.Count(m => m.SumField == "qty") == 3 &&
              spec.Summary.Metrics.Where(m => m.SumField == "qty")
                  .All(m => m.Aggregate == "sumif" && m.Field == "unit"),
            "bughunt-db0007: auto summary splits qty per unit",
            string.Join(",", spec.Summary.Metrics.Select(m =>
                m.Aggregate + ":" + m.Field + ":" + m.SumField + ":" + m.Criteria)));
        Check(!spec.Summary.Metrics.Any(m => m.Aggregate == "sum" &&
              m.Field == "qty"),
            "bughunt-db0007: no combined کیلو+کارتن summary sum");
        // Money total still one plain auto metric.
        Check(spec.Summary.Metrics.Any(m => m.Aggregate == "sum" &&
              m.Field == "total"),
            "bughunt-db0007: money total keeps plain summary sum");

        var plan = DatabaseCompiler.Compile(spec);
        var qtyTotals = plan.Stages
            .Where(s => s.Id.StartsWith("ds-totals-") &&
                s.Args["cells"] is JArray &&
                ((JArray)s.Args["cells"]).OfType<JObject>()
                    .Any(c => (string)c["field"] == "qty"))
            .ToList();
        var qtyCells = qtyTotals
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>())
            .Where(c => (string)c["field"] == "qty" &&
                c["formula"] != null).ToList();
        Check(qtyCells.Count == 3 &&
              qtyCells.All(c => ((string)c["formula"])
                  .Contains("SUMIFS(")),
            "bughunt-db0007: totals row qty split per unit (SUMIFS)",
            string.Join(" | ", qtyCells.Select(c =>
                (string)c["formula"])));
        var qtyValues = qtyTotals
            .SelectMany(s => s.Checks.OfType<JObject>())
            .Where(c => (string)c["kind"] == "formula")
            .Select(c => Convert.ToDouble(c["value"])).OrderBy(v => v).ToList();
        Check(qtyValues.Count == 3 && qtyValues[0] == 0 &&
              qtyValues[1] == 2 && qtyValues[2] == 3,
            "bughunt-db0007: per-unit qty totals 2 کیلو / 3 کارتن, لغو excluded",
            string.Join(",", qtyValues));
        var labels = plan.Stages
            .Where(s => s.Id.StartsWith("ds-totals-") &&
                s.Args["cells"] is JArray)
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>())
            .Select(c => (string)c["value"])
            .Where(v => v != null).ToList();
        Check(labels.Any(l => l.Contains("کیلو")) &&
              labels.Any(l => l.Contains("کارتن")),
            "bughunt-db0007: totals rows labelled per unit",
            string.Join(",", labels));
        // Money total appears exactly once (general row), value 900+8100.
        var moneyCells = plan.Stages
            .Where(s => s.Id.StartsWith("ds-totals-") &&
                s.Args["cells"] is JArray)
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>()
                .Select(c => new { Stage = s, Cell = c }))
            .Where(x => (string)x.Cell["field"] == "total" &&
                x.Cell["formula"] != null).ToList();
        Check(moneyCells.Count == 1 &&
              Convert.ToDouble(moneyCells[0].Stage.Checks
                  .OfType<JObject>()
                  .First(c => (string)c["address"] ==
                      (string)moneyCells[0].Cell["address"])
                  ["value"]) == 9000,
            "bughunt-db0007: money totals row once, 9000, لغو excluded",
            moneyCells.Count.ToString());
    }

    private static void UnitMetricRejection()
    {
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            ShopSpec.Replace("\"entities\"", "\"summary\":{\"metrics\":[{" +
                "\"label\":\"مجموع مقدار\",\"entity\":\"sales\",\"field\":\"qty\"," +
                "\"aggregate\":\"sum\"}]},\"entities\""), out errors);
        Check(bad == null && errors.Any(e => e.Contains("mixes units")),
            "bughunt-db0007: explicit combined qty sum rejected with fix",
            string.Join("; ", errors));
        bad = DatabaseSpecParser.Parse(
            ShopSpec.Replace("\"entities\"", "\"summary\":{\"metrics\":[{" +
                "\"label\":\"مقدار تکمیل\",\"entity\":\"sales\",\"field\":\"status\"," +
                "\"criteria\":\"تکمیل\",\"sumField\":\"qty\"," +
                "\"aggregate\":\"sumif\"}]},\"entities\""), out errors);
        Check(bad == null && errors.Any(e => e.Contains("mixes units")),
            "bughunt-db0007: sumif-by-status qty rejected (still mixes units)",
            string.Join("; ", errors));
        // Per-unit sumif is the honest form and must pass.
        var good = Parse(
            ShopSpec.Replace("\"entities\"", "\"summary\":{\"metrics\":[{" +
                "\"label\":\"مقدار کیلو\",\"entity\":\"sales\",\"field\":\"unit\"," +
                "\"criteria\":\"کیلو\",\"sumField\":\"qty\"," +
                "\"aggregate\":\"sumif\"}]},\"entities\""),
            "bughunt-db0007: per-unit sumif metric accepted");
        Check(good != null, "bughunt-db0007: per-unit metric spec non-null");
    }

    private static void MixedUnitLabelNeedsColumn()
    {
        // مقدار (لیتر/کیلو) totalled with no unit column: litres and kilos
        // would land in one SUM with nothing to split by.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"تیل\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"fuel\",\"label\":\"نوع تیل\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار (لیتر/کیلو)\",\"type\":\"number\"," +
            "\"total\":true}],\"rows\":[{\"fuel\":\"پترول\",\"qty\":20}]}]}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("unit")),
            "bughunt-db0007: (لیتر/کیلو) total without unit column rejected",
            string.Join("; ", errors));
    }

    private static void TemplatesPerUnit()
    {
        List<string> errors;
        var fuel = DatabaseTemplates.Load("fuel_station",
            new JObject { ["organization"] = "نمونه" }, out errors, TemplateReader);
        Check(fuel != null, "bughunt-db0007: fuel template loads",
            string.Join("; ", errors));
        if (fuel != null)
        {
            foreach (string key in new[] { "daily_sales", "credit_sales", "purchases" })
                Check(AccountingSemantics.UnitField(fuel.Entity(key)) != null,
                    "bughunt-db0007: fuel " + key + " has unit column");
            Check(!fuel.Summary.Metrics.Any(m => m.Aggregate == "sum" &&
                  (m.Field == "book_stock" || m.Field == "variance")),
                "bughunt-db0007: fuel tank stock not summed لیتر+کیلو");
            Check(fuel.Summary.Metrics.Any(m => m.Aggregate == "sumif" &&
                  m.SumField == "book_stock" && m.Criteria == "لیتر"),
                "bughunt-db0007: fuel tank stock per unit in summary");
            var plan = DatabaseCompiler.Compile(fuel);
            Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
                "bughunt-db0007: fuel plan within stage bound",
                plan.Stages.Count.ToString());
        }
        var pharmacy = DatabaseTemplates.Load("pharmacy",
            new JObject { ["organization"] = "نمونه" }, out errors, TemplateReader);
        Check(pharmacy != null, "bughunt-db0007: pharmacy template loads",
            string.Join("; ", errors));
        if (pharmacy != null)
            Check(!pharmacy.Summary.Metrics.Any(m => m.Aggregate == "sum" &&
                  m.Field == "stock"),
                "bughunt-db0007: medicine stock not summed across پته/کارتن/بوتل");
        var grocery = DatabaseTemplates.Load("grocery",
            new JObject { ["organization"] = "نمونه" }, out errors, TemplateReader);
        Check(grocery != null, "bughunt-db0007: grocery template loads",
            string.Join("; ", errors));
        if (grocery != null)
        {
            var plan = DatabaseCompiler.Compile(grocery);
            Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
                "bughunt-db0007: grocery plan within stage bound",
                plan.Stages.Count.ToString());
            // No plain SUM over the qty column anywhere in totals stages.
            var sales = grocery.Entity("sales");
            string qtyCol = DatabaseCompiler.ColumnLetter(
                sales.FieldIndex("qty") + 1);
            Check(!plan.Stages.Any(s => s.Id.StartsWith("ds-totals-") &&
                  (string)s.Args["sheet"] == sales.Sheet &&
                  s.Args["cells"] is JArray &&
                  ((JArray)s.Args["cells"]).OfType<JObject>()
                      .Any(c => ((string)c["formula"] ?? "")
                          .StartsWith("=SUM(" + qtyCol))),
                "bughunt-db0007: grocery qty never plain-SUMmed across units");
        }
    }

    private static void AllTemplatesStillBuild()
    {
        foreach (string name in DatabaseTemplates.Names)
        {
            List<string> errors;
            var spec = DatabaseTemplates.Load(name,
                new JObject { ["organization"] = "نمونه" }, out errors,
                TemplateReader);
            Check(spec != null,
                "bughunt-db0007: template loads " + name,
                string.Join("; ", errors));
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
                "bughunt-db0007: template within stage bound " + name,
                plan.Stages.Count.ToString());
            // No auto/explicit summary metric may plain-sum a quantity
            // in a unit-mixing entity.
            Check(!spec.Summary.Metrics.Any(m =>
                    (m.Aggregate == "sum" || m.Aggregate == "average") &&
                    AccountingSemantics.UnitField(spec.Entity(m.Entity)) != null &&
                    AccountingSemantics.IsQuantityLike(spec.Entity(m.Entity),
                        spec.Entity(m.Entity).Field(m.Field ?? ""))),
                "bughunt-db0007: no cross-unit summary sum in " + name);
        }
    }

    private static void SingleCurrencyFormats()
    {
        var spec = Parse(
            "{\"title\":\"قرض\",\"language\":\"fa\",\"entities\":[{\"key\":\"pay\"," +
            "\"sheet\":\"قرض\",\"title\":\"قرض\",\"fields\":[" +
            "{\"key\":\"due\",\"label\":\"مبلغ (دالر)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"paid\",\"label\":\"پرداخت (دالر)\",\"type\":\"money\" }," +
            "{\"key\":\"balance\",\"label\":\"باقی‌مانده (دالر)\",\"type\":\"formula\"," +
            "\"formula\":\"{due}-{paid}\",\"total\":true}," +
            "{\"key\":\"pkr\",\"label\":\"مبلغ (کلدار)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"due\":10.5,\"paid\":0,\"pkr\":100}]}]}",
            "bughunt-db0007: USD-only spec parses");
        if (spec == null) return;
        var pay = spec.Entity("pay");
        Check(DatabaseCompiler.NumberFormatFor(spec, pay, pay.Field("due")) ==
              DesignSystem.MoneyFormatUsdFa,
            "bughunt-db0007: (دالر) money wears USD format, not AFN");
        Check(DatabaseCompiler.NumberFormatFor(spec, pay, pay.Field("balance")) ==
              DesignSystem.MoneyFormatUsdFa,
            "bughunt-db0007: (دالر) formula keeps cents + USD label");
        Check(DatabaseCompiler.NumberFormatFor(spec, pay, pay.Field("pkr")) ==
              DesignSystem.MoneyFormatPkrFa,
            "bughunt-db0007: (کلدار) money wears PKR format, not AFN");
    }

    private static void WordEnumWhitelists()
    {
        // Host COM cannot run here; pin the whitelist-throw contract in
        // source (unknown enum values must not silently become the
        // opposite/default transformation).
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        string root = null;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            { root = dir.FullName; break; }
            dir = dir.Parent;
        }
        Check(root != null, "bughunt-db0007: repo root located for Word contract");
        if (root == null) return;
        string src = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs"));
        Check(src.Contains("case must be upper, lower, title or sentence"),
            "bughunt-db0007: selection.case whitelist-throws, no silent UPPER");
        Check(src.Contains("sel.Rows.Count!=1") &&
              src.Contains("sel.Columns.Count!=1"),
            "bughunt-db0007: table delete row/column require single selection");
        Check(src.Contains("titleOrTag is required") &&
              src.Contains("refusing an ambiguous delete"),
            "bughunt-db0007: content_control.delete refuses empty/ambiguous key");
    }

    private static void ExcelJournalPolicy()
    {
        foreach (string id in new[] { "range.delete_rows", "range.merge",
                     "validation.clear", "conditional.formula",
                     "filter.apply", "sort.range", "table.delete",
                     "range.text_to_columns", "range.copy",
                     "range.clear_all", "hyperlink.delete", null, "" })
            Check(!JournalSnapshotPolicy.ExcelRangeReversible(id),
                "bughunt-db0007: " + (id ?? "null") +
                " not range-reversible (snapshot cannot restore it)");
        foreach (string id in new[] { "range.clear_contents",
                     "range.fill_down", "range.find_replace",
                     "range.copy_values", "Range.Fill_Down" })
            Check(JournalSnapshotPolicy.ExcelRangeReversible(id),
                "bughunt-db0007: " + id + " range-reversible");
    }

    private static void JournalSnapshotCaps()
    {
        string huge = new string('x', 100000);
        var entry = new JournalEntry
        {
            Host = "PowerPoint",
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointShapeState,
                ShapeName = huge,
                CapabilityId = "shape.format",
                ChangedFields = Enumerable.Range(0, 100)
                    .Select(i => "field" + i).ToList(),
                ShapeBefore = new JournalPptShapeState
                {
                    Name = huge, FontName = huge, HyperlinkAddress = huge,
                    AlternativeText = huge, ChartTitle = huge
                },
                ShapeAfter = new JournalPptShapeState { Name = "ok" },
                SlideBefore = new JournalPptSlideState
                {
                    LayoutName = huge, DesignName = huge, FooterText = huge
                },
                Cells = new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot
                    {
                        Row = 1, Col = 1, Kind = "text", Value = "v",
                        NumberFormat = huge, FontName = huge
                    }
                }
            }
        };
        ChangeJournalStore.Prepare(entry);
        var snap = entry.Snapshot;
        Check(snap.Truncated,
            "bughunt-db0007: over-cap snapshot strings disable revert");
        Check(snap.ShapeName.Length <= 401 && snap.ChangedFields.Count <= 32 &&
              snap.ShapeBefore.Name.Length <= 401 &&
              snap.ShapeBefore.AlternativeText.Length <= 4001 &&
              snap.SlideBefore.FooterText.Length <= 4001 &&
              snap.Cells[0].NumberFormat.Length <= 401 &&
              snap.Cells[0].FontName.Length <= 401,
            "bughunt-db0007: snapshot strings capped for storage",
            snap.ShapeName.Length + "/" + snap.ChangedFields.Count + "/" +
            snap.ShapeBefore.AlternativeText.Length);
        Check(!entry.Reversible,
            "bughunt-db0007: capped snapshot not offered as reversible");
        // Payload holes: Reject must not be offered when the snapshot
        // lacks what its revert needs (vacuous/unguarded revert).
        Check(!new JournalEntry { Snapshot = new JournalSnapshot {
                Kind = JournalRevertKind.ExcelRange, Sheet = "S",
                Cells = new List<JournalCellSnapshot>() } }.Reversible,
            "bughunt-db0007: empty ExcelRange cells not reversible");
        Check(!new JournalEntry { Snapshot = new JournalSnapshot {
                Kind = JournalRevertKind.WordRangeText,
                BeforeText = "old" } }.Reversible,
            "bughunt-db0007: Word text without after-guard not reversible");
        Check(!new JournalEntry { Snapshot = new JournalSnapshot {
                Kind = JournalRevertKind.PowerPointCreatedShape } }.Reversible,
            "bughunt-db0007: unidentified created shape not reversible");
        Check(new JournalEntry {
                DocumentKey = JournalEntry.DocumentKeyFor(
                    @"C:\docs\letter.docx"),
                Snapshot = new JournalSnapshot {
                Kind = JournalRevertKind.WordRangeText,
                BeforeText = "old", AfterText = "" } }.Reversible,
            "bughunt-db0007: deletion (empty after-text) still reversible");
    }
}
