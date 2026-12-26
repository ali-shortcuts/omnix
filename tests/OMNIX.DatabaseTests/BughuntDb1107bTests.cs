using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 058b9a8, cycle
// 2026-12-24 11:07 Kabul, confirmed backlog + fresh particles).
// Named Db1107b in final: Db1107 is the 2026-12-23 11:07 shard.
// COM-bound fixes are source contracts, as in previous shards.
// Where final already had a stronger form (255 criteria compile
// to SUMPRODUCT instead of throwing; shape resolution is the
// ambiguity-checked resolver), assertions check that form.
internal static class BughuntDb1107bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static string Src(string path)
    { return System.IO.File.ReadAllText(path); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        Criteria255();
        CurrencySwap();
        SnapshotTypeSensitive();
        DeadMetricCriteria();
        PartialStageJournal();
        ComplexScriptFont();
        PptRtlSilentFail();
        AstralTrims();
        RevisionKeyTruncation();
        PersianShapeIndex();
        MultiStepRollback();
        PptPreviewTarget();
    }

    private static void Criteria255()
    {
        // Excel *IF(S) rejects criteria >255 chars with #VALUE!;
        // inside IFERROR that became a silent blank total. Final
        // compiles long criteria to SUMPRODUCT equality instead
        // of refusing (stronger than the lane's throw).
        string longCount = FormulaCatalog.CountIf(
            "فروش", "B", 5, 204, new string('x', 256));
        Check(longCount.Contains("SUMPRODUCT(") &&
              !longCount.Contains("COUNTIF("),
            "bughunt-db1107: COUNTIF criteria over 255 uses SUMPRODUCT",
            longCount);
        string longSum = FormulaCatalog.SumIfs(
            "فروش", "F", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(
                    "B", new string('x', 256))
            });
        Check(longSum.Contains("SUMPRODUCT(") &&
              !longSum.Contains("SUMIFS("),
            "bughunt-db1107: SUMIFS criteria over 255 uses SUMPRODUCT",
            longSum);
        Check(FormulaCatalog.CountIf(
                "فروش", "B", 5, 204, new string('x', 255))
                .Contains("COUNTIF("),
            "bughunt-db1107: 255-char criteria still COUNTIF");

        // Runtime key cell over the limit: aggregate formula must
        // fall back to SUMPRODUCT instead of SUMIFS #VALUE!.
        string account = new string('ح', 260);
        var spec = Parse(
            "{\"title\":\"دفتر نقدی\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"cash_book\",\"sheet\":\"دفتر نقدی\",\"title\":\"دفتر نقدی\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"account\",\"label\":\"صندوق\",\"type\":\"text\"}," +
            "{\"key\":\"received\",\"label\":\"دریافت (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"balance\",\"label\":\"مانده نقدی (افغانی)\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"account\",\"terms\":[" +
            "{\"entity\":\"cash_book\",\"matchField\":\"account\",\"valueField\":\"received\",\"sign\":1}]}}]," +
            "\"rows\":[{\"account\":\"" + account + "\",\"received\":7000}]}]}",
            "bughunt-db1107: long-key cash book parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var agg = plan.Stages.FirstOrDefault(
            s => s.Id == "db-aggregate-cash_book-balance");
        string formula = agg == null ? "" : (string)agg.Args["formula"];
        Check(formula.Contains("SUMPRODUCT(") &&
              formula.Contains(
                  "LEN(SUBSTITUTE(SUBSTITUTE(SUBSTITUTE($B5") &&
              formula.Contains(")>254)") &&
              formula.Contains("SUMIFS("),
            "bughunt-db1107: long key uses SUMPRODUCT fallback",
            formula);
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static string CatalogueSpec(string pullField)
    {
        return "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"نرخ فروش (دالر)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"sell_price\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            pullField +
            "],\"rows\":[{\"item\":\"برنج\"}]}]}";
    }

    private static void CurrencySwap()
    {
        // USD catalogue rate snapshot into an AFN-labelled field
        // silently relabelled the amount.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(CatalogueSpec(
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (افغانی)\"," +
            "\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\"," +
            "\"matchField\":\"name\",\"valueField\":\"sell_price\"}}"),
            out errors);
        Check(spec == null && errors.Any(e =>
                e.Contains("relabelled")),
            "bughunt-db1107: snapshot currency swap refused",
            string.Join("; ", errors));
        spec = DatabaseSpecParser.Parse(CatalogueSpec(
            "{\"key\":\"price_display\",\"label\":\"نرخ فعلی (افغانی)\"," +
            "\"type\":\"money\",\"autoFrom\":{\"entity\":\"goods\"," +
            "\"matchField\":\"name\",\"valueField\":\"sell_price\"}}"),
            out errors);
        Check(spec == null && errors.Any(e =>
                e.Contains("relabelled")),
            "bughunt-db1107: autoFrom currency swap refused",
            string.Join("; ", errors));
        // Same currency both sides stays legal.
        Parse(CatalogueSpec(
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (دالر)\"," +
            "\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\"," +
            "\"matchField\":\"name\",\"valueField\":\"sell_price\"}}"),
            "bughunt-db1107: same-currency snapshot parses");
    }

    private static void SnapshotTypeSensitive()
    {
        // Numeric catalogue code 123 vs text key "123": MATCH leaves
        // نرخ فعلی blank, so the build-time snapshot fill must not
        // store the price either.
        string json =
            "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"code\",\"label\":\"کود جنس\",\"type\":\"number\"}," +
            "{\"key\":\"sell_price\",\"label\":\"نرخ فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"code\":123,\"sell_price\":500}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"item\",\"label\":\"کود جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"code\"}}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (افغانی)\"," +
            "\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\"," +
            "\"matchField\":\"code\",\"valueField\":\"sell_price\"}}]," +
            "\"rows\":[{\"item\":\"123\"}]}]}";
        // Final is stronger than the lane: a numeric lookup key is
        // refused at parse time outright, so the text-key snapshot
        // can never be stored in the first place.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec == null && errors.Any(e =>
                e.Contains("MATCH never matches")),
            "bughunt-db1107: numeric-code lookup refused, no snapshot",
            string.Join("; ", errors));
    }

    private static void DeadMetricCriteria()
    {
        string Base(string metric) =>
            "{\"title\":\"حاضری\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"attendance\",\"sheet\":\"حاضری\",\"title\":\"حاضری\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"حاضر\",\"غایب\"]}," +
            "{\"key\":\"days\",\"label\":\"روزها\",\"type\":\"number\"}]," +
            "\"rows\":[{\"name\":\"احمد\",\"status\":\"حاضر\",\"days\":20}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            metric + "]}}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(Base(
            "{\"label\":\"حاضرها\",\"entity\":\"attendance\"," +
            "\"field\":\"status\",\"criteria\":\"حاظر\"," +
            "\"aggregate\":\"countif\"}"), out errors);
        Check(spec == null && errors.Any(e =>
                e.Contains("always count zero")),
            "bughunt-db1107: dead choice criteria refused",
            string.Join("; ", errors));
        spec = DatabaseSpecParser.Parse(Base(
            "{\"label\":\"روزها\",\"entity\":\"attendance\"," +
            "\"field\":\"days\",\"criteria\":\"زیاد\"," +
            "\"aggregate\":\"countif\"}"), out errors);
        Check(spec == null && errors.Any(e =>
                e.Contains("always count zero")),
            "bughunt-db1107: dead numeric criteria refused",
            string.Join("; ", errors));
        Parse(Base(
            "{\"label\":\"حاضرها\",\"entity\":\"attendance\"," +
            "\"field\":\"status\",\"criteria\":\"حاضر\"," +
            "\"aggregate\":\"countif\"}"),
            "bughunt-db1107: live criteria parses");
    }

    private static void PartialStageJournal()
    {
        // COM stage creates its sheet then throws: Applied stays 0
        // but the attempt must be reported so the sheet is probed
        // and journalled for Reject.
        bool created = false;
        var runner = new StageRunner
        {
            Apply = stage =>
            {
                created = true;
                throw new InvalidOperationException("COM died");
            }
        };
        var stages = new List<CompiledStage>
        {
            new CompiledStage
            {
                Id = "db-create-goods", Tool = "create_data_table",
                Description = "create", RevealSheet = "اجناس"
            }
        };
        var result = runner.RunAsync(stages)
            .GetAwaiter().GetResult();
        Check(created && result.Applied == 0 &&
              result.Attempted == 1 &&
              result.FailedStageMayHaveApplied &&
              result.Outcome == StageRunOutcome.ApplyFailed,
            "bughunt-db1107: partial COM stage reported attempted",
            result.Outcome + " applied=" + result.Applied +
            " attempted=" + result.Attempted);
        var rejected = new StageRunner
        {
            BeforeWrite = stage => "no",
            Apply = stage => { }
        }.RunAsync(stages).GetAwaiter().GetResult();
        Check(rejected.Attempted == 0 &&
              !rejected.FailedStageMayHaveApplied,
            "bughunt-db1107: rejected stage not attempted");
        string executor = Src("src/OMNIX.Core/Tools/ToolExecutor.cs");
        Check(executor.Contains("FailedStageMayHaveApplied") &&
              executor.Contains("probedSheets"),
            "bughunt-db1107: partial build probes+journals sheet");
    }

    private static void ComplexScriptFont()
    {
        string wordLane = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        Check(!wordLane.Contains("try { style.Font.NameBi") &&
              !wordLane.Contains("try { sel.Font.NameBi") &&
              !wordLane.Contains("try { range.Font.NameBi"),
            "bughunt-db1107: Word NameBi failures not swallowed");
        Check(wordLane.Contains("style.Font.NameBi, font") &&
              wordLane.Contains("sel.Font.NameBi, plan.FontName"),
            "bughunt-db1107: Word NameBi read-back verified");
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("ft.NameBi=n") &&
              engine.Contains("ft.SizeBi=size.Value"),
            "bughunt-db1107: selection.font sets complex-script");
        string ppt = Src(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        Check(ppt.Contains("range.Font.NameComplexScript = plan.FontName") &&
              ppt.Contains("range.Font.NameComplexScript = cellFont"),
            "bughunt-db1107: PPT NameComplexScript set (text+table)");
    }

    private static void PptRtlSilentFail()
    {
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(!ppt.Contains("if (read >= 0)"),
            "bughunt-db1107: unreadable RTL read-back fails");
        Check(ppt.Contains("Verify(read == (rtl ? 1 : 0)"),
            "bughunt-db1107: RTL direction verified exactly");
    }

    private static void AstralTrims()
    {
        string cut = PowerPointFidelity.TruncateSafe(
            new string('a', 119) + "\U0001F600x", 120);
        Check(cut.Length == 119 &&
              !char.IsHighSurrogate(cut[cut.Length - 1]),
            "bughunt-db1107: TruncateSafe keeps astral whole",
            "len=" + cut.Length);
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(!engine.Contains(".Substring(0,160)") &&
              !engine.Contains("Substring(0, 2000)") &&
              !engine.Contains("Substring(0, 600)"),
            "bughunt-db1107: engine preview trims astral-safe");
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(ppt.Contains("TruncateSafe(value, 120)"),
            "bughunt-db1107: PPT Short trim astral-safe");
    }

    private static void RevisionKeyTruncation()
    {
        string prefix = new string('a', 400);
        var a = new WordRevisionInfo
        {
            Type = "insert", Author = "ali", DateText = "1403",
            Story = "main", Start = 0, End = 405,
            Text = prefix,
            TextHash = WordReview.HashTextChunks(
                new[] { prefix, "AAAAA" })
        };
        var b = new WordRevisionInfo
        {
            Type = "insert", Author = "ali", DateText = "1403",
            Story = "main", Start = 0, End = 405,
            Text = prefix,
            TextHash = WordReview.HashTextChunks(
                new[] { prefix, "BBBBB" })
        };
        Check(WordReview.RevisionKey(a) != WordReview.RevisionKey(b),
            "bughunt-db1107: revision tail past 400 changes key");
        Check(WordReview.RevisionKey(a).Length == 32,
            "bughunt-db1107: revision key is 32 hex chars");
        // Chunk boundary inside a surrogate pair hashes like whole.
        string whole = "x\U0001F600y";
        Check(WordReview.HashTextChunks(new[] { whole }) ==
              WordReview.HashTextChunks(
                  new[] { "x\uD83D", "\uDE00y" }),
            "bughunt-db1107: chunked hash surrogate-boundary safe");
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("info.TextHash = RevisionTextHash(range)"),
            "bughunt-db1107: COM reader hashes full revision text");
    }

    private static void PersianShapeIndex()
    {
        int index;
        Check(PowerPointFidelity.TryShapeIndex("۲", out index) &&
              index == 2,
            "bughunt-db1107: Persian shape index parses");
        Check(PowerPointFidelity.TryShapeIndex("١٢", out index) &&
              index == 12,
            "bughunt-db1107: Arabic-Indic shape index parses");
        Check(!PowerPointFidelity.TryShapeIndex("2.0", out index) &&
              !PowerPointFidelity.TryShapeIndex("شکل ۲", out index),
            "bughunt-db1107: non-integer shape names stay names");
        Check(Throws(() => PowerPointFidelity.ValidateGroupShapes(
                new JObject
                {
                    ["shapes"] = new JArray("۲", "2")
                })),
            "bughunt-db1107: group duplicate across digit scripts");
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        string adapter = Src(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(ppt.Contains("TryShapeIndex(entry") &&
              adapter.Contains("TryShapeIndex(raw") &&
              engine.Contains("ResolveShapeChecked(slide(),"),
            "bughunt-db1107: all shape resolvers accept Persian index");
    }

    private static void MultiStepRollback()
    {
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(ppt.Contains("touchedSlides") &&
              ppt.Contains("changed series were rolled back") &&
              ppt.Contains("changed slides were rolled back"),
            "bughunt-db1107: PPT multi-step rollback+count report");
        string wordLane = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        Check(wordLane.Contains("oldFontBi") &&
              wordLane.Contains("rolled back to its previous values"),
            "bughunt-db1107: Word style modify rollback");
    }

    private static void PptPreviewTarget()
    {
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(ppt.Contains("ValidatePreviewTarget") &&
              ppt.Contains("RequireTable(shape)") &&
              ppt.Contains("RequireChart(shape)"),
            "bughunt-db1107: table/chart preview target validated");
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains(
                "OfficeCapabilityPowerPoint.ValidatePreviewTarget(p,id"),
            "bughunt-db1107: preview path validates target live");
    }
}
