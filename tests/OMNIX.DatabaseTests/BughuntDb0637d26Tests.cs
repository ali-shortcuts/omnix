using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Logging;

// db0637d26 (2026-12-26 06:37 Kabul, database lane):
// backlog (1) astral defined names: char.IsLetter on a
// surrogate half rejected every astral-plane letter/digit
// name Excel allows. backlog (2) OnWarningContinue seam
// throw was labelled verification_failed though the
// verification warning was already recorded and the seam
// (plan advance) is what stopped the build. backlog (3)
// display truncations (spec repair hint, monitor failure
// reason) split surrogate pairs into lone surrogates.
// Fresh: GuardCreateTableStages mirrored only the table
// builder's bounds/headers, so "=..." choice/metric-label
// cells and programmatic over-long/invalid cells compiled
// clean and died mid-build in ExcelTableBuilder.ValidateCell
// after earlier sheets existed; parser also accepted
// "=..." choices/metric labels it rejects in sample text.
internal static class BughuntDb0637d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        AstralDefinedNames();
        OnWarningContinueSeam();
        DisplayTruncations();
        CreateTableCellGuard();
    }

    private static void AstralDefinedNames()
    {
        // Deseret capital letter U+10400, math digit U+1D7CE.
        Check(HostGuards.IsValidDefinedName("\U00010400abc"),
            "db0637d26: astral letter may start a defined name");
        Check(HostGuards.IsValidDefinedName("a\U0001D7CE"),
            "db0637d26: astral digit may continue a defined name");
        Check(HostGuards.IsValidDefinedName("_\U00010428x") &&
              HostGuards.IsValidDefinedName("\\\U00010400"),
            "db0637d26: astral letter after _ and backslash");
        Check(!HostGuards.IsValidDefinedName("\U0001F600abc") &&
              !HostGuards.IsValidDefinedName("a\U0001F600"),
            "db0637d26: astral symbol still not a name character");
        Check(!HostGuards.IsValidDefinedName("\uD800abc") &&
              !HostGuards.IsValidDefinedName("a\uDC00"),
            "db0637d26: lone surrogate still rejected");
        // 255 cap counts UTF-16 units, as Excel stores them.
        string max = string.Concat(
            Enumerable.Repeat("\U00010400", 127)) + "a";
        Check(max.Length == 255 &&
              HostGuards.IsValidDefinedName(max) &&
              !HostGuards.IsValidDefinedName(max + "a"),
            "db0637d26: 255 UTF-16 unit cap with astral letters");
        Check(!HostGuards.IsValidDefinedName("R1C1") &&
              !HostGuards.IsValidDefinedName("A1") &&
              HostGuards.IsValidDefinedName("XFE1"),
            "db0637d26: reference-name rules unchanged");
    }

    private static CompiledStage Stage(string id)
    {
        return new CompiledStage
        { Id = id, Description = "table", Tool = "write_to_cell" };
    }

    private static void OnWarningContinueSeam()
    {
        int applied = 0;
        var ends = new List<string>();
        var runner = new StageRunner
        {
            Apply = s => applied++,
            Verify = s => Task.FromResult("POSTCONDITIONS FAILED x"),
            OnWarningContinue = s =>
            { throw new InvalidOperationException("plan advance io"); },
            OnStageEnd = (s, ms, o) => ends.Add(o)
        };
        var result = runner.RunAsync(new List<CompiledStage>
            { Stage("s1"), Stage("s2") }).GetAwaiter().GetResult();
        Check(result.Outcome == StageRunOutcome.Rejected &&
              result.Completed == 1 && result.Applied == 1 &&
              result.Verified == 0 && result.Warnings.Count == 1 &&
              result.WarningStageIds.Count == 1 &&
              result.WarningStageIds[0] == "s1" &&
              result.FailedStageId == "s1" && applied == 2 &&
              ends.Count == 1 && ends[0] == "rejected",
            "db0637d26: OnWarningContinue throw is seam-rejected",
            result.Outcome + " completed=" + result.Completed +
            " applied=" + applied + " ends=" +
            string.Join(",", ends));
        // Seam succeeding still continues with the warning.
        var okEnds = new List<string>();
        var ok = new StageRunner
        {
            Apply = s => { },
            Verify = s => Task.FromResult(
                s.Id == "s1" ? "POSTCONDITIONS FAILED x"
                             : "POSTCONDITIONS PASSED"),
            OnWarningContinue = s => { },
            OnStageEnd = (s, ms, o) => okEnds.Add(o)
        }.RunAsync(new List<CompiledStage>
            { Stage("s1"), Stage("s2") }).GetAwaiter().GetResult();
        Check(ok.Outcome == StageRunOutcome.Completed &&
              ok.Completed == 2 && ok.Verified == 1 &&
              ok.Warnings.Count == 1 &&
              okEnds.Count == 2 && okEnds[0] == "warning" &&
              okEnds[1] == "verified",
            "db0637d26: warning-continue success unchanged");
        // Cancellation at the seam stays Stopped.
        var stopped = new StageRunner
        {
            Apply = s => { },
            Verify = s => Task.FromResult("POSTCONDITIONS FAILED x"),
            OnWarningContinue = s =>
            { throw new OperationCanceledException(); }
        }.RunAsync(new List<CompiledStage> { Stage("s1") })
            .GetAwaiter().GetResult();
        Check(stopped.Outcome == StageRunOutcome.Stopped &&
              stopped.Completed == 1 && stopped.Warnings.Count == 1,
            "db0637d26: OnWarningContinue cancel stays stopped");
    }

    private static void DisplayTruncations()
    {
        string astral = "\U0001F600";
        // Monitor failure reason caps at 240: astral straddles.
        // Spaced words: a 239-char unbroken token would be
        // redacted as a secret before the cap ever runs.
        string reason = RuntimeDiagnosticJournal.FailureReason(
            string.Concat(Enumerable.Repeat("ab ", 79)) + "ab" +
            astral + " tail");
        Check(!DatabaseSpecParser.HasUnsafeText(reason),
            "db0637d26: FailureReason never splits a surrogate",
            "len=" + reason.Length);
        // Spec repair hint Short() caps at 60: astral straddles.
        string value = new string('x', 59) + astral + "tail";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"kind\",\"label\":\"Kind\"," +
            "\"type\":\"choice\",\"choices\":[\"a\",\"b\"]}]," +
            "\"rows\":[{\"kind\":\"" + value + "\"}]}]}",
            out errors);
        Check(spec == null && errors.Count > 0 &&
              !DatabaseSpecParser.HasUnsafeText(
                  string.Join("; ", errors)),
            "db0637d26: spec error echo never splits a surrogate",
            string.Join("; ", errors));
    }

    private static DatabaseSpec ParseOk(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static bool CompileThrows(DatabaseSpec spec)
    {
        try { DatabaseCompiler.Compile(spec); return false; }
        catch (ArgumentException) { return true; }
    }

    private static void CreateTableCellGuard()
    {
        // "=..." choice: sample text already rejects this shape;
        // a choice must too (long lists land as lists-sheet cells,
        // where the table builder refuses formula-looking text).
        List<string> errors;
        var badChoice = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"kind\",\"label\":\"Kind\"," +
            "\"type\":\"choice\",\"choices\":[\"=SUM(A1)\",\"b\"]}]}]}",
            out errors);
        Check(badChoice == null &&
              errors.Any(e => e.Contains("choice")),
            "db0637d26: formula-looking choice rejected at parse",
            string.Join("; ", errors));
        // "=..." summary metric label lands as a summary cell.
        var badMetric = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\"}]}]," +
            "\"summary\":{\"sheet\":\"Summary\",\"title\":\"Summary\"," +
            "\"metrics\":[{\"label\":\"=SUM(A1)\",\"entity\":\"items\"," +
            "\"aggregate\":\"count\"}]}}",
            out errors);
        Check(badMetric == null &&
              errors.Any(e => e.Contains("metric")),
            "db0637d26: formula-looking metric label rejected",
            string.Join("; ", errors));
        // Programmatic spec (templates/composition bypass the
        // parser): over-long and formula-looking sample cells
        // must fail at compile, before any sheet is written.
        var spec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\"}],\"rows\":[{\"name\":\"ok\"}]}]}",
            "db0637d26: guard fixture parses");
        if (spec == null) return;
        spec.Entities[0].Rows[0]["name"] = new string('x', 501);
        Check(CompileThrows(spec),
            "db0637d26: over-long sample cell rejected at compile");
        spec.Entities[0].Rows[0]["name"] = "=SUM(A1)";
        Check(CompileThrows(spec),
            "db0637d26: formula-looking sample cell rejected");
        spec.Entities[0].Rows[0]["name"] = "ok";
        Check(!CompileThrows(spec),
            "db0637d26: clean spec still compiles");
    }
}
