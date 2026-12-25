using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Round-3 database-compiler regression tests: blocking/correctness defects
// only (weak-model crashes, invalid Excel formulas, silent blank pulls,
// capacity-counting summary metrics, partial-build citation honesty).
public static class Round3DatabaseTests
{
    private static Action<bool, string> _check;

    private static void Check(bool condition, string name)
    {
        _check(condition, name);
    }

    private static DatabaseSpec Parse(string json, out List<string> errors)
    {
        return DatabaseSpecParser.Parse(json, out errors);
    }

    private static string SpecWithFormula(string formula)
    {
        return "{\"title\":\"t\",\"language\":\"en\",\"entities\":[{\"key\":\"a\"," +
               "\"sheet\":\"A\",\"title\":\"A\",\"fields\":[" +
               "{\"key\":\"fee\",\"label\":\"Fee\",\"type\":\"money\"}," +
               "{\"key\":\"paid\",\"label\":\"Paid\",\"type\":\"money\"}," +
               "{\"key\":\"bal\",\"label\":\"Bal\",\"type\":\"formula\",\"formula\":\"" +
               formula + "\"}],\"rows\":[{\"fee\":10,\"paid\":4}]}]}";
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        List<string> errors;

        // --- template loading: weak-model parameter types must not crash ---
        var spec = DatabaseTemplates.Load("fuel_station",
            new JObject { ["organization"] = 123 }, out errors);
        Check(spec == null && errors.Any(e => e.Contains("organization must be a JSON string")),
            "r3 template: numeric organization is a repair hint, not a crash");
        spec = DatabaseTemplates.Load("school", new JObject(), out errors,
            name => "not json");
        Check(spec == null && errors.Any(e => e.Contains("could not be loaded")),
            "r3 template: invalid template JSON is an error, not a throw");
        spec = DatabaseTemplates.Load("school", new JObject(), out errors,
            name => null);
        Check(spec == null && errors.Count > 0,
            "r3 template: null template JSON is an error, not a throw");

        // --- spec parser: malformed shapes are named, not silently dropped ---
        Check(DatabaseSpecParser.Parse((JObject)null, errors = new List<string>()) == null &&
              errors.Count > 0,
            "r3 spec: null root is an error, not a crash");
        spec = Parse("{\"title\":\"t\",\"compose\":\"customer\"}", out errors);
        Check(spec != null && spec.Entities.Any(e => e.Primitive == "customer"),
            "r3 spec: compose as string is repaired, not rejected");
        spec = Parse("{\"title\":\"t\",\"language\":\"en\",\"entities\":[{\"key\":\"a\"," +
                     "\"sheet\":\"A\",\"title\":\"A\",\"fields\":[{\"key\":\"price\"," +
                     "\"label\":\"Price\",\"type\":\"money\",\"autoFrom\":\"goods\"}]}]}",
                     out errors);
        Check(spec == null && errors.Any(e => e.Contains("autoFrom must be an object")),
            "r3 spec: autoFrom as string is named, not silently dropped");

        // --- formula grammar: invalid arithmetic never reaches Excel ---
        foreach (string bad in new[]
                 { "{fee}+", "{fee} {paid}", "({fee}-{paid}", "{fee}-{paid})",
                   "1.2.3*{fee}", "{fee}**{paid}", "()", "{fee}/", ".+{fee}" })
        {
            spec = Parse(SpecWithFormula(bad), out errors);
            Check(spec == null && errors.Any(e => e.Contains("not well-formed")),
                "r3 formula: rejects " + bad);
        }
        foreach (string good in new[]
                 { "{fee}-{paid}", "({fee}-{paid})/2", "2*{fee}+1", "-{fee}",
                   "{fee}*-1", ".5*{fee}", "{fee}*5." })
        {
            spec = Parse(SpecWithFormula(good), out errors);
            Check(spec != null, "r3 formula: accepts " + good);
        }

        // Repeated-placeholder cycle is detected (and terminates).
        string repeated = string.Join("+", Enumerable.Repeat("{b}", 40).ToArray());
        spec = Parse("{\"title\":\"t\",\"language\":\"en\",\"entities\":[{\"key\":\"a\"," +
                     "\"sheet\":\"A\",\"title\":\"A\",\"fields\":[" +
                     "{\"key\":\"x\",\"label\":\"X\",\"type\":\"money\"}," +
                     "{\"key\":\"b\",\"label\":\"B\",\"type\":\"formula\",\"formula\":\"{c}+{x}\"}," +
                     "{\"key\":\"c\",\"label\":\"C\",\"type\":\"formula\",\"formula\":\"" +
                     repeated + "\"}],\"rows\":[{\"x\":1}]}]}", out errors);
        Check(spec == null && errors.Any(e => e.Contains("cycle")),
            "r3 formula: repeated-placeholder cycle rejected");

        // --- autoFrom: matchField must be the lookup-offered field ---
        string autoFromSpec =
            "{\"title\":\"t\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"Goods\",\"title\":\"Goods\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"code\",\"label\":\"Code\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"Sell\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"Rice\",\"code\":\"R1\",\"sell_price\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"Good\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"unit_price\",\"label\":\"Unit\",\"type\":\"money\"," +
            "\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"MATCH\"," +
            "\"valueField\":\"sell_price\"}}]," +
            "\"rows\":[{\"good\":\"Rice\"}]}]}";
        spec = Parse(autoFromSpec.Replace("MATCH", "code"), out errors);
        Check(spec == null && errors.Any(e => e.Contains("matchField")),
            "r3 autoFrom: matchField != lookup field rejected (would pull blank)");
        spec = Parse(autoFromSpec.Replace("MATCH", "name"), out errors);
        Check(spec != null, "r3 autoFrom: matching matchField accepted");

        // --- summary count: no text field must not count capacity rows ---
        spec = Parse("{\"title\":\"t\",\"language\":\"en\",\"entities\":[{\"key\":\"a\"," +
                     "\"sheet\":\"A\",\"title\":\"A\",\"fields\":[" +
                     "{\"key\":\"amount\",\"label\":\"Amount\",\"type\":\"money\"}]," +
                     "\"rows\":[{\"amount\":5}]}]}", out errors);
        Check(spec != null, "r3 count: money-only spec parses");
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.First(s => s.Id == "db-summary");
        string summaryJson = summary.Args.ToString();
        Check(summaryJson.Contains("SUMPRODUCT(--(((ISBLANK('A'!$B$5:$B$204)=FALSE))>0))") &&
              !summaryJson.Contains("$A$5:$A$204"),
            "r3 count: counts rows by typed money column B, not id column A");
        string explanation = FormulaExplainer.ForMetric(spec, spec.Summary.Metrics[0]);
        Check(explanation != null && explanation.Contains("B5:B204"),
            "r3 count: explainer cites the same column the compiler counts");

        // --- Jalali sample cells are canonicalized ---
        spec = Parse("{\"title\":\"t\",\"entities\":[{\"key\":\"a\",\"sheet\":\"الف\"," +
                     "\"title\":\"الف\",\"fields\":[{\"key\":\"d\",\"label\":\"تاریخ\"," +
                     "\"type\":\"jalali-date\"}],\"rows\":[{\"d\":\"1403/7/5\"}]}]}",
                     out errors);
        Check(spec != null, "r3 jalali: unpadded sample parses");
        plan = DatabaseCompiler.Compile(spec);
        var create = plan.Stages.First(s => s.Id == "db-create-a");
        Check(create.Args.ToString().Contains("1403/07/05"),
            "r3 jalali: sample cell written canonical yyyy/mm/dd");
        int y, m, d;
        Check(!JalaliCalendar.TryParse("-1403-07-15", out y, out m, out d),
            "r3 jalali: leading minus rejected");
        Check(!JalaliCalendar.TryParse("1403/ 07/15", out y, out m, out d),
            "r3 jalali: padded part rejected");
        Check(JalaliCalendar.TryParse("۱۴۰۳/۰۷/۱۵", out y, out m, out d) &&
              y == 1403 && m == 7 && d == 15,
            "r3 jalali: Persian digits still parse");

        // --- chained repeated formulas evaluate once per distinct input ---
        string chain = string.Join("+", Enumerable.Repeat("{b}", 20).ToArray());
        spec = Parse("{\"title\":\"t\",\"language\":\"en\",\"entities\":[{\"key\":\"a\"," +
                     "\"sheet\":\"A\",\"title\":\"A\",\"fields\":[" +
                     "{\"key\":\"x\",\"label\":\"X\",\"type\":\"money\"}," +
                     "{\"key\":\"b\",\"label\":\"B\",\"type\":\"formula\",\"formula\":\"{x}+{x}\"}," +
                     "{\"key\":\"c\",\"label\":\"C\",\"type\":\"formula\",\"formula\":\"" +
                     chain + "\"}],\"rows\":[{\"x\":1}]}]}", out errors);
        Check(spec != null, "r3 eval: repeated chain parses");
        double value;
        Check(DatabaseCompiler.TryEvaluateFormula(spec, spec.Entities[0],
                  spec.Entities[0].Field("c"), spec.Entities[0].Rows[0], out value) &&
              Math.Abs(value - 40) < 0.001,
            "r3 eval: repeated chain value exact");

        // --- formula catalog: criteria literals + literal-aware scanning ---
        Check(FormulaCatalog.CountIf("S", "A", 5, 204, "حاضر*").Contains("حاضر~*"),
            "r3 countif: wildcard in criteria escaped to literal");
        Check(FormulaCatalog.SumIf("S", "A", "B", 5, 204, "a?b~c").Contains("a~?b~~c"),
            "r3 sumif: ? and ~ in criteria escaped to literal");
        var functions = FormulaCatalog.FunctionsUsed("=IF(A1=\"SUM(\",1,0)");
        Check(functions.Contains("IF") && !functions.Contains("SUM"),
            "r3 functions: SUM( inside string literal is not a function");
        functions = FormulaCatalog.FunctionsUsed("='SUM('!A1+MAX(B1:B2)");
        Check(functions.Contains("MAX") && !functions.Contains("SUM"),
            "r3 functions: SUM( inside sheet name is not a function");

        // --- design: rate is not a percent; hostile design object is safe ---
        var en = new DatabaseSpec { Language = "en" };
        Check(DesignSystem.NumberFormatFor(en, new DbField
                  { Key = "exchange_rate", Label = "Exchange rate", Type = "number" }) ==
              DesignSystem.IntegerFormat,
            "r3 design: exchange_rate number is not percent-formatted");
        Check(DesignSystem.NumberFormatFor(en, new DbField
                  { Key = "rate", Label = "Rate %", Type = "number" }) ==
              DesignSystem.PercentFormat,
            "r3 design: Rate % label still percent-formatted");
        var hostile = JObject.Parse(
            "{\"language\":123,\"subtitle\":{\"text\":\"Sub\",\"row\":99999999999999999999}}");
        var rowPlan = DesignSystem.ResolveExcelRows(hostile, 4, 3, DateTime.Today);
        Check(rowPlan != null && rowPlan.SubtitleRowNumber == DesignSystem.SubtitleRow,
            "r3 design: non-string language / huge row in design object do not crash");

        // --- lexicon / intent normalization ---
        Check(DariLexicon.NormalizeHeading("منظوری") == "منظوری",
            "r3 lexicon: canonical heading normalizes to itself");
        Check(DariLexicon.NormalizeHeading("بنزین فروشی") == "تانگ تیل",
            "r3 lexicon: forbidden variant still maps to canonical");
        Check(AfghanIntent.Detect("تانگ\u200Dتیل").Template == "fuel_station",
            "r3 intent: ZWJ-joined تانگ‌تیل still detected");
        Check(AfghanIntent.Detect("\uFEFFتانگ تیل").Template == "fuel_station",
            "r3 intent: BOM-prefixed request still detected");

        // --- stage runner: null verification is a failure, not a crash ---
        int applies = 0;
        var runner = new StageRunner
        {
            Apply = stage => { applies++; },
            Verify = stage => Task.FromResult<string>(null)
        };
        var result = runner.RunAsync(new List<CompiledStage>
        {
            new CompiledStage { Id = "s1", Tool = "format_range", Description = "fmt" }
        }).GetAwaiter().GetResult();
        Check(!result.Success && result.Warnings.Count == 1 &&
              result.Completed == 1 && applies == 2,
            "r3 stages: null verification -> VerificationFailed after one repair");

        // --- partial-build citations + preview freeze address ---
        spec = Parse(SpecWithFormula("{fee}-{paid}"), out errors);
        plan = DatabaseCompiler.Compile(spec);
        int createIndex = plan.Stages.FindIndex(s => s.Id == "db-create-a");
        var partial = DatabaseCitations.Build(spec, plan, createIndex + 1);
        Check(partial.Any(c => c.Kind == CitationKind.Table) &&
              partial.All(c => c.Kind != CitationKind.ReadyRange &&
                               c.Kind != CitationKind.FormulaColumn),
            "r3 citations: create-only partial build cites table, not ready/formula ranges");
        var full = DatabaseCitations.Build(spec, plan);
        Check(full.Any(c => c.Kind == CitationKind.ReadyRange) &&
              full.Any(c => c.Kind == CitationKind.FormulaColumn),
            "r3 citations: full build cites ready/formula ranges");

        var wideFields = string.Join(",", Enumerable.Range(1, 7).Select(i =>
            "{\"key\":\"f" + i + "\",\"label\":\"F" + i + "\",\"type\":\"text\"}").ToArray());
        spec = Parse("{\"title\":\"t\",\"language\":\"en\",\"entities\":[{\"key\":\"a\"," +
                     "\"sheet\":\"A\",\"title\":\"A\",\"fields\":[" + wideFields + "]}]}",
                     out errors);
        Check(spec != null, "r3 preview: wide spec parses");
        plan = DatabaseCompiler.Compile(spec);
        var diff = BuildPreviewDiff.Build(spec, plan);
        Check(diff.Entries.Any(e => e.Kind == PreviewDiffKind.FreezePanes &&
                                    e.Sheet == "A" && e.Address == "B5"),
            "r3 preview: wide-table freeze cited at B5, where compiler freezes");
    }
}
