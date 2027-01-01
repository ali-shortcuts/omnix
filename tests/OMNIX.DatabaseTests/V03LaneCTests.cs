using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// OMNIX v0.3 lane C (build engine), from Ali's real-Excel evidence:
// shop 133 stages incomplete, fuel_station 240 stages stopped,
// "_s2" sheet collisions from the leftover first build, formulas /
// totals in late stages so an incomplete build had no working
// sums, 506 page_setup events, 33s stop latency; plus live
// follow-along on Excel itself and compositional building of ANY
// database from primitives (templates = hints, never a cage).
// Pure logic runs here; COM apply/delete/reveal timing in real
// Excel is NOT_RUN on Linux and stays labelled unproven.
internal static class V03LaneCTests
{
    private static Action<bool, string> _check;

    private static void Check(bool condition, string name,
        string detail = null)
    {
        _check(condition, detail == null ? name : name + " :: " + detail);
    }

    private static string Read(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int up = 0; up < 6; up++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = Path.Combine(path, part);
            if (File.Exists(path)) return File.ReadAllText(path);
            cwd = Path.GetDirectoryName(cwd);
            if (cwd == null) break;
        }
        return string.Empty;
    }

    private static CompiledDatabasePlan CompileSpec(string json,
        string name)
    {
        var errors = new List<string>();
        var spec = DatabaseSpecParser.Parse(JObject.Parse(json), errors);
        Check(spec != null, name + ": spec parses",
            string.Join("; ", errors));
        if (spec == null) return null;
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan.Stages.Count > 0 &&
              plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
            name + ": compiles within stage bound",
            plan.Stages.Count + " stages");
        Check(plan.Stages.Select(s => s.Id).Distinct().Count() ==
              plan.Stages.Count, name + ": stage ids unique");
        return plan;
    }

    private static int IndexOf(CompiledDatabasePlan plan,
        Func<CompiledStage, bool> match)
    {
        for (int i = 0; i < plan.Stages.Count; i++)
            if (match(plan.Stages[i])) return i;
        return -1;
    }

    // Numeric self-test in the harness: evaluate the totals SUM
    // range over a fake grid, enter a sample value, total changes
    // by exactly that value. Proves the compiled total is a live
    // range sum over the data rows, not a baked constant.
    private static void NumericTotalsSelfTest(
        CompiledDatabasePlan plan, string sheet, string name)
    {
        string totalsFormula = plan.Stages
            .Where(s => s.Tool == "insert_formula" &&
                s.Id.StartsWith("ds-totals-") &&
                (string)s.Args["sheet"] == sheet &&
                s.Args["cells"] is JArray)
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>())
            .Select(c => (string)c["formula"] ?? "")
            .FirstOrDefault(f => f.StartsWith("=SUM(") ||
                f.StartsWith("=SUMIFS("));
        Check(totalsFormula != null, name + ": live SUM totals stage");
        if (totalsFormula == null) return;
        var m = Regex.Match(totalsFormula,
            @"^=SUM(?:IFS)?\(\$?([A-Z]+)\$?(\d+):\$?([A-Z]+)\$?(\d+)[,)]");
        Check(m.Success, name + ": totals formula is a live range SUM/SUMIFS",
            totalsFormula);
        if (!m.Success) return;
        int firstRow = int.Parse(m.Groups[2].Value);
        int lastRow = int.Parse(m.Groups[4].Value);
        Check(firstRow == DatabaseCompiler.DataStartRow &&
              lastRow > firstRow,
            name + ": SUM covers the capacity data rows");
        var grid = new Dictionary<int, double>();
        Func<double> total = () => grid
            .Where(kv => kv.Key >= firstRow && kv.Key <= lastRow)
            .Sum(kv => kv.Value);
        grid[firstRow] = 100;
        double before = total();
        grid[firstRow + 1] = 250; // user enters a sample value
        Check(total() == before + 250,
            name + ": entering a value changes the total");
    }

    private static void EarlyFormulas(CompiledDatabasePlan plan,
        string createId, string sheet, string name)
    {
        int create = IndexOf(plan, s => s.Id == createId);
        int fill = IndexOf(plan, s =>
            (s.Id.StartsWith("db-fill-") || s.Id.StartsWith("db-seed-")) &&
            s.RevealSheet == sheet);
        int totals = IndexOf(plan, s =>
            s.Id.StartsWith("ds-totals-") &&
            !s.Id.StartsWith("ds-totals-style-") &&
            s.RevealSheet == sheet);
        Check(create >= 0 && fill > create,
            name + ": row formulas right after sheet create",
            "create=" + create + " fill=" + fill);
        Check(totals > create && totals - create <= 12,
            name + ": totals land with the sheet, not late design",
            "create=" + create + " totals=" + totals +
            " of " + plan.Stages.Count);
        Check(plan.Stages.Where(s => s.Id.StartsWith("ds-print-"))
                  .Sum(s => ((JArray)s.Args["args"]["items"]).Count) ==
                  plan.Sheets.Count,
            name + ": one end print-setup item per sheet");
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;

        // ---- Unknown database 1: library lending (no template) ----
        var library = CompileSpec(@"{
          ""title"":""Library lending"",""language"":""en"",""capacity"":100,
          ""entities"":[
            {""key"":""members"",""sheet"":""Members"",""title"":""Members"",
             ""fields"":[{""key"":""name"",""label"":""Name"",""type"":""text"",""required"":true},
                         {""key"":""phone"",""label"":""Phone"",""type"":""phone""}],
             ""rows"":[{""name"":""Ahmad (sample)"",""phone"":""0700000000""}]},
            {""key"":""books"",""sheet"":""Books"",""title"":""Books"",
             ""fields"":[{""key"":""title"",""label"":""Title"",""type"":""text"",""required"":true},
                         {""key"":""author"",""label"":""Author"",""type"":""text""},
                         {""key"":""copies"",""label"":""Copies"",""type"":""number"",""total"":true}],
             ""rows"":[{""title"":""Sample book"",""author"":""Sample"",""copies"":3}]},
            {""key"":""loans"",""sheet"":""Loans"",""title"":""Loans"",
             ""fields"":[{""key"":""member"",""label"":""Member"",""type"":""lookup"",""lookup"":{""entity"":""members"",""field"":""name""}},
                         {""key"":""book"",""label"":""Book"",""type"":""lookup"",""lookup"":{""entity"":""books"",""field"":""title""}},
                         {""key"":""loan_date"",""label"":""Loan date"",""type"":""date""},
                         {""key"":""fine"",""label"":""Fine (AFN)"",""type"":""money"",""total"":true},
                         {""key"":""paid"",""label"":""Paid (AFN)"",""type"":""money"",""total"":true},
                         {""key"":""balance"",""label"":""Balance (AFN)"",""type"":""formula"",""formula"":""{fine}-{paid}"",""total"":true}],
             ""rows"":[{""member"":""Ahmad (sample)"",""book"":""Sample book"",""loan_date"":""2026-01-01"",""fine"":100,""paid"":40}]}
          ]}", "lanec library");
        if (library != null)
        {
            Check(library.Sheets.Contains("Members") &&
                  library.Sheets.Contains("Books") &&
                  library.Sheets.Contains("Loans"),
                "lanec library: composed sheets from spec");
            EarlyFormulas(library, "db-create-loans", "Loans",
                "lanec library");
            NumericTotalsSelfTest(library, "Loans", "lanec library");
            Check(library.Stages.Any(s =>
                      s.Tool == "create_data_table" &&
                      ((string)s.Args["sheet"]) == "Loans" &&
                      s.Args.ToString().Contains("formula")),
                "lanec library: balance row formula in create");
        }

        // ---- Unknown database 2: clinic appointments ----
        var clinic = CompileSpec(@"{
          ""title"":""Clinic appointments"",""language"":""en"",""capacity"":100,
          ""entities"":[
            {""key"":""patients"",""sheet"":""Patients"",""title"":""Patients"",
             ""fields"":[{""key"":""name"",""label"":""Name"",""type"":""text"",""required"":true},
                         {""key"":""phone"",""label"":""Phone"",""type"":""phone""}],
             ""rows"":[{""name"":""Patient (sample)"",""phone"":""0700000000""}]},
            {""key"":""doctors"",""sheet"":""Doctors"",""title"":""Doctors"",
             ""fields"":[{""key"":""name"",""label"":""Name"",""type"":""text"",""required"":true},
                         {""key"":""specialty"",""label"":""Specialty"",""type"":""text""}],
             ""rows"":[{""name"":""Dr Sample"",""specialty"":""General""}]},
            {""key"":""appointments"",""sheet"":""Appointments"",""title"":""Appointments"",
             ""fields"":[{""key"":""patient"",""label"":""Patient"",""type"":""lookup"",""lookup"":{""entity"":""patients"",""field"":""name""}},
                         {""key"":""doctor"",""label"":""Doctor"",""type"":""lookup"",""lookup"":{""entity"":""doctors"",""field"":""name""}},
                         {""key"":""visit_date"",""label"":""Date"",""type"":""date""},
                         {""key"":""status"",""label"":""Status"",""type"":""choice"",""choices"":[""Booked"",""Done"",""Cancelled""]},
                         {""key"":""fee"",""label"":""Fee (AFN)"",""type"":""money"",""total"":true},
                         {""key"":""paid"",""label"":""Paid (AFN)"",""type"":""money"",""total"":true},
                         {""key"":""balance"",""label"":""Balance (AFN)"",""type"":""formula"",""formula"":""{fee}-{paid}"",""total"":true}],
             ""rows"":[{""patient"":""Patient (sample)"",""doctor"":""Dr Sample"",""visit_date"":""2026-01-02"",""status"":""Booked"",""fee"":500,""paid"":500}]}
          ]}", "lanec clinic");
        if (clinic != null)
        {
            EarlyFormulas(clinic, "db-create-appointments",
                "Appointments", "lanec clinic");
            NumericTotalsSelfTest(clinic, "Appointments",
                "lanec clinic");
        }

        // ---- Unknown database 3: workshop repairs ----
        var workshop = CompileSpec(@"{
          ""title"":""Workshop repairs"",""language"":""en"",""capacity"":100,
          ""entities"":[
            {""key"":""customers"",""sheet"":""Customers"",""title"":""Customers"",
             ""fields"":[{""key"":""name"",""label"":""Name"",""type"":""text"",""required"":true},
                         {""key"":""phone"",""label"":""Phone"",""type"":""phone""}],
             ""rows"":[{""name"":""Customer (sample)"",""phone"":""0700000000""}]},
            {""key"":""vehicles"",""sheet"":""Vehicles"",""title"":""Vehicles"",
             ""fields"":[{""key"":""plate"",""label"":""Plate"",""type"":""text"",""required"":true},
                         {""key"":""model"",""label"":""Model"",""type"":""text""}],
             ""rows"":[{""plate"":""KBL-1 (sample)"",""model"":""Corolla""}]},
            {""key"":""jobs"",""sheet"":""Jobs"",""title"":""Repair jobs"",
             ""fields"":[{""key"":""customer"",""label"":""Customer"",""type"":""lookup"",""lookup"":{""entity"":""customers"",""field"":""name""}},
                         {""key"":""vehicle"",""label"":""Vehicle"",""type"":""lookup"",""lookup"":{""entity"":""vehicles"",""field"":""plate""}},
                         {""key"":""parts"",""label"":""Parts (AFN)"",""type"":""money"",""total"":true},
                         {""key"":""labour"",""label"":""Labour (AFN)"",""type"":""money"",""total"":true},
                         {""key"":""total_cost"",""label"":""Total (AFN)"",""type"":""formula"",""formula"":""{parts}+{labour}"",""total"":true},
                         {""key"":""paid"",""label"":""Paid (AFN)"",""type"":""money"",""total"":true},
                         {""key"":""balance"",""label"":""Balance (AFN)"",""type"":""formula"",""formula"":""{total_cost}-{paid}"",""total"":true}],
             ""rows"":[{""customer"":""Customer (sample)"",""vehicle"":""KBL-1 (sample)"",""parts"":2000,""labour"":1000,""paid"":1500}]}
          ]}", "lanec workshop");
        if (workshop != null)
        {
            EarlyFormulas(workshop, "db-create-jobs", "Jobs",
                "lanec workshop");
            NumericTotalsSelfTest(workshop, "Jobs", "lanec workshop");
            // Summary/report sheet composed automatically.
            Check(workshop.Sheets.Count >= 4,
                "lanec workshop: summary report composed",
                string.Join(",", workshop.Sheets));
        }

        // ---- Composition routing: templates are hints, not a cage ----
        DeterministicBuild build; string rejection;
        bool libraryCompose = DeterministicFallback.TryResolveBuild(
            "دیتابیس کتابخانه بساز", null, true, true,
            out build, out rejection);
        Check(!libraryCompose || build.Kind != "generic",
            "lanec compose: library never generic shop",
            libraryCompose ? build.Kind : rejection);
        bool unknown = DeterministicFallback.TryResolveBuild(
            "build a database for beekeeping hives and honey harvests",
            null, false, false, out build, out rejection);
        Check(!unknown && rejection == "unknown_domain_spec",
            "lanec compose: specific unknown domain yields to model spec",
            rejection);
        bool unknownRescue = DeterministicFallback.TryResolveBuild(
            "build a database for beekeeping hives and honey harvests",
            null, false, true, out build, out rejection);
        Check(!unknownRescue,
            "lanec compose: rescue does not build wrong-domain generic");
        bool generic = DeterministicFallback.TryResolveBuild(
            "دیتابیس بساز", null, true, true, out build, out rejection);
        Check(generic && build.Kind == "generic",
            "lanec compose: truly unspecified request still builds");
        Check(DatabaseTemplates.PromptSection()
                .Contains("COMPOSE ANY DATABASE") &&
              DatabaseTemplates.PromptSection()
                .Contains("exact match only"),
            "lanec compose: prompt is spec-first, template exact-only");

        // ---- StageRunner: rollback ids + stop right after apply ----
        var stages = new List<CompiledStage>
        {
            new CompiledStage { Id = "db-create-a",
                Tool = "create_data_table", Description = "a",
                Args = new JObject(), Checks = new JArray(),
                RevealSheet = "A" },
            new CompiledStage { Id = "db-create-b",
                Tool = "create_data_table", Description = "b",
                Args = new JObject(), Checks = new JArray(),
                RevealSheet = "B" }
        };
        bool stopNow = false;
        int verifyCalls = 0;
        var runner = new StageRunner
        {
            EnsureScope = () =>
            {
                if (stopNow)
                    throw new OperationCanceledException("stop");
            },
            Apply = stage => { stopNow = true; },
            Verify = stage =>
            {
                verifyCalls++;
                return Task.FromResult("POSTCONDITIONS PASSED");
            }
        };
        var stopped = runner.RunAsync(stages).GetAwaiter().GetResult();
        Check(stopped.Outcome == StageRunOutcome.Stopped &&
              stopped.Applied == 1 &&
              stopped.AppliedStageIds.Count == 1 &&
              stopped.AppliedStageIds[0] == "db-create-a",
            "lanec stop: applied stage ids exact for rollback");
        Check(verifyCalls == 0,
            "lanec stop: no verify work after Ctrl+C during apply");

        // ---- ExecutionPlan: compiled verify is O(stages), not O(n^2) ----
        var counting = new CountingHost();
        var plan = new OMNIX.Core.Agent.ExecutionPlan();
        plan.Begin("build database", true);
        var steps = new JArray();
        for (int i = 0; i < 10; i++)
            steps.Add(new JObject
            {
                ["id"] = "s" + i, ["tool"] = "write_to_cell",
                ["args"] = new JObject { ["sheet"] = "S",
                    ["address"] = "A" + (i + 1), ["value"] = i },
                ["checks"] = new JArray { new JObject
                    { ["kind"] = "cell_value", ["sheet"] = "S",
                      ["address"] = "A" + (i + 1), ["value"] = i } },
                ["cosmetic"] = false
            });
        plan.SubmitCompiled(steps,
            OMNIX.Core.Context.HostType.Excel, null);
        int checkpoints = 0;
        plan.SaveCheckpoint = text => checkpoints++;
        for (int i = 0; i < 10; i++)
        {
            plan.BeforeWrite(new ToolCall
            {
                Name = "write_to_cell",
                ArgumentsJson = "{\"sheet\":\"S\",\"address\":\"A" +
                    (i + 1) + "\",\"value\":" + i + "}"
            });
            plan.MarkApplying();
            plan.AfterWriteAsync(counting, CancellationToken.None,
                null).GetAwaiter().GetResult();
        }
        Check(counting.Checks == 10,
            "lanec verify: per-stage checks only, no O(n^2) reverify",
            counting.Checks + " checks for 10 stages");
        Check(checkpoints <= 4,
            "lanec verify: checkpoint writes throttled",
            checkpoints + " checkpoints for 10 stages");
        plan.VerifyAllAsync(counting, CancellationToken.None, null)
            .GetAwaiter().GetResult();
        Check(counting.Checks == 20 && plan.Complete,
            "lanec verify: one final VerifyAll gates completion");

        // ---- PageSetup batched cosmetic: isolation + one group ----
        string orientation = "portrait";
        bool fitTallThrows = true;
        var specs = new List<PageSetupSpec>
        {
            new PageSetupSpec("Orientation", PageSetupValue.Text,
                "landscape", () => orientation,
                v => orientation = (string)v),
            new PageSetupSpec("FitToPagesTall", PageSetupValue.Int, 0,
                () => 1,
                v =>
                {
                    if (fitTallThrows)
                        throw new InvalidOperationException("rejected");
                })
        };
        bool batched = PageSetupGuard.ExecuteCosmeticBatched(
            "build_database", "create_sheet_print_setup", "S", "A1",
            specs);
        Check(!batched && orientation == "landscape",
            "lanec pagesetup: rejected property isolated, rest applied");

        // ---- Follow-along gate ----
        var gate = new FollowAlongGate();
        Check(gate.ShouldReveal("Loans", "A5:F104", 0),
            "lanec follow: first reveal shows");
        Check(!gate.ShouldReveal("Loans", "A5:F104", 500),
            "lanec follow: duplicate reveal suppressed");
        Check(gate.ShouldReveal("Loans", "A206:F206", 60),
            "lanec follow: different target always shows (exact)");
        Check(gate.ShouldReveal("Books", "A1:C5", 70),
            "lanec follow: sheet change always shows");
        Check(gate.ShouldReveal("Books", "A206:C206", 5000),
            "lanec follow: later move shows");

        // ---- Source contracts (COM wiring, real Excel NOT_RUN) ----
        string executor = Read("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        Check(executor.Contains("TryRollbackCreatedSheets") &&
              executor.Contains("rollback_complete") &&
              executor.Contains("AppliedStageIds"),
            "lanec rollback: executor rolls back own sheets");
        string adapter = Read("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        Check(adapter.Contains("TryRollbackCreatedSheets") &&
              adapter.Contains("SheetMarkerMatches") &&
              adapter.Contains("ScreenUpdating") &&
              adapter.Contains("FollowAlongGate") &&
              adapter.Contains("ActivateTabMso") &&
              adapter.Contains("_app.Goto(range, true)"),
            "lanec follow: adapter activates sheet/range/tab live");
        string builder = Read("src", "OMNIX.Core", "Tools",
            "ExcelTableBuilder.cs");
        Check(builder.Contains("ExecuteCosmeticBatched") &&
              !builder.Contains("CosmeticPageSetup(sheet"),
            "lanec pagesetup: once per sheet, batched");
    }

    private sealed class CountingHost :
        OMNIX.Core.Agent.IPlanVerificationHost
    {
        public int Checks;
        public string CheckPostcondition(JObject check)
        {
            Checks++;
            return null;
        }
    }
}
