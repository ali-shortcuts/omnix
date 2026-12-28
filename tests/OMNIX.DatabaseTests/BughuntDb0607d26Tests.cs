using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;

// db0607d26 (2026-12-26 06:07 Kabul, database lane):
// backlog (1) 31-char sheet limit: Excel counts UTF-16
// code units (LEN of an astral char is 2), so the
// Length<=31 checks are right; but the lists-sheet
// truncation was the one unguarded cut and could split
// a surrogate pair. backlog (2) PaceVerify seam throw
// after apply was labelled verification_failed though
// Verify never ran. Fresh: sheet-name validators
// outside DatabaseSpec allowed bidi/lone-surrogate
// names; ExcelAnalysis table-name guard diverged from
// defined-name rules (Persian rejected, R1C1 allowed);
// pivot/chart names+title allowed unsafe text.
internal static class BughuntDb0607d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        SheetNameUtf16();
        PaceVerifySeam();
        SheetValidatorsUnsafe();
        TableNameGuard();
        PivotChartUnsafe();
    }

    private static void SheetNameUtf16()
    {
        string astral = "\U0001F600"; // 2 UTF-16 units
        string fifteen = string.Concat(Enumerable.Repeat(astral, 15));
        Check(DatabaseSpecParser.IsValidSheetName(fifteen + "x") &&
              HostGuards.IsValidWorksheetName(fifteen + "x"),
            "db0607d26: 15 astral + 1 = 31 UTF-16 units valid");
        Check(!DatabaseSpecParser.IsValidSheetName(fifteen + astral) &&
              !HostGuards.IsValidWorksheetName(fifteen + astral),
            "db0607d26: 16 astral = 32 UTF-16 units invalid");
        // Combining marks each count one unit, as in Excel.
        Check(DatabaseSpecParser.IsValidSheetName(
                  "e" + new string('\u0301', 30)),
            "db0607d26: base + 30 combining marks = 31 valid");
        Check(!DatabaseSpecParser.IsValidSheetName(
                  "e" + new string('\u0301', 31)),
            "db0607d26: base + 31 combining marks = 32 invalid");
        // Lists-sheet truncation must not split a pair:
        // "Lists" + 25 x = 30 units, astral straddles 31.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"kind\",\"label\":\"Kind\"," +
            "\"type\":\"choice\",\"choices\":\"provinces\"}]}]}",
            out errors);
        Check(spec != null, "db0607d26: choice spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec,
            new string('x', 25) + astral);
        string lists = plan.Sheets[0];
        Check(lists.Length == 30 &&
              !DatabaseSpecParser.HasUnsafeText(lists) &&
              DatabaseSpecParser.IsValidSheetName(lists),
            "db0607d26: lists truncation never splits surrogate",
            "len=" + lists.Length);
    }

    private static CompiledStage Stage(string tool)
    {
        return new CompiledStage
        { Id = "s1", Description = "table", Tool = tool };
    }

    private static void PaceVerifySeam()
    {
        // PaceVerify / verify-reveal throw AFTER apply but
        // BEFORE Verify: verification never ran, so the
        // seam is rejected (Applied still tells the truth),
        // never verification_failed.
        foreach (bool pace in new[] { true, false })
        {
            int verifies = 0;
            var ends = new List<string>();
            var runner = new StageRunner
            {
                Apply = s => { },
                Verify = s =>
                {
                    verifies++;
                    return Task.FromResult("POSTCONDITIONS PASSED");
                },
                OnStageEnd = (s, ms, o) => ends.Add(o)
            };
            if (pace)
                runner.PaceVerify = () =>
                { throw new InvalidOperationException("pace io"); };
            else
                runner.OnPhase = (s, phase) =>
                {
                    if (phase == "verify")
                        throw new InvalidOperationException("reveal io");
                };
            var result = runner.RunAsync(
                new List<CompiledStage> { Stage("create_data_table") })
                .GetAwaiter().GetResult();
            Check(result.Outcome == StageRunOutcome.Rejected &&
                  result.Applied == 1 && result.Attempted == 1 &&
                  result.Verified == 0 && verifies == 0 &&
                  ends.Count == 1 && ends[0] == "rejected",
                "db0607d26: pre-verify seam rejected: " +
                    (pace ? "PaceVerify" : "OnPhase"),
                result.Outcome + " applied=" + result.Applied +
                " verifies=" + verifies);
        }
        // Verify itself throwing stays verification_failed.
        var boom = new StageRunner
        {
            Apply = s => { },
            Verify = s =>
            { throw new InvalidOperationException("COM readback"); }
        }.RunAsync(new List<CompiledStage> { Stage("write_to_cell") })
            .GetAwaiter().GetResult();
        Check(boom.Outcome == StageRunOutcome.VerificationFailed &&
              boom.Applied == 1,
            "db0607d26: Verify throw stays verification_failed",
            boom.Outcome.ToString());
    }

    private static void SheetValidatorsUnsafe()
    {
        string[] bad =
        {
            "Data\u202Etxt",   // bidi override spoof
            "Data\u2066txt",   // bidi isolate
            "Data\u200F",      // RLM
            "Data\uFEFF",      // BOM
            "Data\uD800",      // lone high surrogate
            "Data\uDC00x"      // lone low surrogate
        };
        foreach (string name in bad)
        {
            Check(!HostGuards.IsValidWorksheetName(name),
                "db0607d26: HostGuards rejects unsafe sheet name",
                "len=" + name.Length);
            Check(Throws(() =>
                    ExcelAnalysisPlanner.ValidateSheet(name)),
                "db0607d26: ExcelAnalysis rejects unsafe sheet");
            Check(Throws(() => OfficeWriteSafety
                    .ValidateValidationListSource(
                        "='" + name + "'!$A$2:$A$9")),
                "db0607d26: validation source rejects unsafe sheet");
        }
        // ZWNJ Persian and astral names stay legal.
        Check(HostGuards.IsValidWorksheetName("فهرست‌ها") &&
              ExcelAnalysisPlanner.ValidateSheet("فهرست‌ها") ==
                  "فهرست‌ها",
            "db0607d26: ZWNJ sheet name still valid");
    }

    private static void TableNameGuard()
    {
        var headers = new[] { "ولایت", "مبلغ" };
        // Persian table names are legal Excel defined names.
        string faName = null;
        try { faName = ExcelAnalysisPlanner.Table("فروش", "A4:B204",
            headers, "فروش_کل", null).Arg("name"); }
        catch (ArgumentException) { }
        Check(faName == "فروش_کل",
            "db0607d26: Persian table name accepted");
        foreach (string bad in new[]
                 { "R1C1", "RC", "R", "C", "Print_Area", "A1" })
            Check(Throws(() => ExcelAnalysisPlanner.Table(
                      "فروش", "A4:B204", headers, bad, null)),
                "db0607d26: table name rejected: " + bad);
        // Outside-grid look-alike is a legal name.
        string xfeName = null;
        try { xfeName = ExcelAnalysisPlanner.Table("فروش", "A4:B204",
            headers, "XFE1", null).Arg("name"); }
        catch (ArgumentException) { }
        Check(xfeName == "XFE1",
            "db0607d26: XFE1 table name accepted");
    }

    private static void PivotChartUnsafe()
    {
        var headers = new[] { "ولایت", "مبلغ" };
        Check(Throws(() => ExcelAnalysisPlanner.Pivot(
                  "فروش", "A4:B204", headers, new[] { "ولایت" },
                  "مبلغ", "sum", null, "D4", "Pivot\u202E1")),
            "db0607d26: pivot name bidi rejected");
        Check(Throws(() => ExcelAnalysisPlanner.Chart(
                  "فروش", "A4:B204", headers, "ولایت",
                  new[] { "مبلغ" }, "column", "Title\uD800",
                  "Chart1")),
            "db0607d26: chart title lone surrogate rejected");
        Check(Throws(() => ExcelAnalysisPlanner.Chart(
                  "فروش", "A4:B204", headers, "ولایت",
                  new[] { "مبلغ" }, "column", "Title",
                  "Chart\u200F1")),
            "db0607d26: chart name RLM rejected");
    }
}
