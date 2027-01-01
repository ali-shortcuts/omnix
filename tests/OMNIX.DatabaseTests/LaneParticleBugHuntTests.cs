using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Lane 3 particle bug hunt (Ali real-Excel failure classes, repo-wide):
// cosmetic COM failure aborting builds, gates/warnings returning
// terminal failure instead of auto-continuing, success without
// verified writes, raw invoke XML leaking into chat, mode-state stale
// overrides, WPF visual-tree type errors, name-shadowing compile
// traps. Pure logic runs here; WPF/COM-only wiring is source-contract
// asserted (real Office proof stays issue #53).
public static class LaneParticleBugHuntTests
{
    private sealed class PassHost :
        OMNIX.Core.Agent.IPlanVerificationHost
    {
        public string CheckPostcondition(
            Newtonsoft.Json.Linq.JObject check)
        {
            // Cosmetic format check fails; functional checks pass.
            return (string)check["kind"] == "format"
                ? "format differs" : null;
        }
    }

    private static string Read(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int up = 0; up < 6; up++)
        {
            string path = cwd;
            foreach (string part in parts) path = Path.Combine(path, part);
            if (File.Exists(path)) return File.ReadAllText(path);
            cwd = Path.GetDirectoryName(cwd);
            if (cwd == null) break;
        }
        return string.Empty;
    }

    private static CompiledStage Stage(string id, string tool, bool cosmetic)
    {
        return new CompiledStage
        {
            Id = id, Tool = tool, Description = id, Cosmetic = cosmetic,
            Args = new Newtonsoft.Json.Linq.JObject(),
            Checks = new Newtonsoft.Json.Linq.JArray()
        };
    }

    private static StageRunResult Run(StageRunner runner,
        List<CompiledStage> stages)
    {
        return runner.RunAsync(stages).GetAwaiter().GetResult();
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;

        // --- Cosmetic stage COM failure warns and continues ---
        var applied = new List<string>();
        var warned = new List<string>();
        var cosmeticRunner = new StageRunner
        {
            Apply = stage =>
            {
                applied.Add(stage.Id);
                if (stage.Id == "db-freeze-x")
                    throw new InvalidOperationException("No active window");
            },
            Verify = stage => Task.FromResult("POSTCONDITIONS PASSED"),
            OnWarningContinue = stage => warned.Add(stage.Id)
        };
        var cosmeticResult = Run(cosmeticRunner, new List<CompiledStage>
        {
            Stage("db-create-x", "create_data_table", false),
            Stage("db-freeze-x", "execute_office_capability", true),
            Stage("db-summary", "create_data_table", false)
        });
        check(cosmeticResult.Outcome == StageRunOutcome.Completed &&
              cosmeticResult.Completed == 3 &&
              cosmeticResult.Warnings.Count == 1 &&
              applied.Contains("db-summary") &&
              warned.Count == 1 && warned[0] == "db-freeze-x",
            "particle: cosmetic freeze failure warns, build completes all stages");

        // Functional stage failure still fails the build honestly.
        var functionalRunner = new StageRunner
        {
            Apply = stage =>
            {
                if (stage.Id == "db-validate-x")
                    throw new InvalidOperationException("validation COM");
            },
            Verify = stage => Task.FromResult("POSTCONDITIONS PASSED")
        };
        var functionalResult = Run(functionalRunner, new List<CompiledStage>
        {
            Stage("db-create-x", "create_data_table", false),
            Stage("db-validate-x", "execute_office_capability", false),
            Stage("db-summary", "create_data_table", false)
        });
        check(functionalResult.Outcome == StageRunOutcome.ApplyFailed &&
              functionalResult.Completed == 1,
            "particle: functional stage failure still aborts honestly");

        // Verification warning waives the step so the next stage is
        // not plan-rejected against it (executor seam fired).
        var verifyWarned = new List<string>();
        var verifyRunner = new StageRunner
        {
            Apply = stage => { },
            Verify = stage => Task.FromResult(
                stage.Id == "db-format-x"
                    ? "CHANGE APPLIED, POSTCONDITIONS FAILED"
                    : "POSTCONDITIONS PASSED"),
            OnWarningContinue = stage => verifyWarned.Add(stage.Id)
        };
        var verifyResult = Run(verifyRunner, new List<CompiledStage>
        {
            Stage("db-format-x", "format_range", true),
            Stage("db-summary", "create_data_table", false)
        });
        check(verifyResult.Outcome == StageRunOutcome.Completed &&
              verifyResult.Completed == 2 &&
              verifyWarned.Count == 1,
            "particle: verification warning waives step, later stages run");

        // Compiler marks cosmetic vs functional stages correctly.
        List<string> errors;
        var spec = DatabaseTemplates.Load("shop", new Newtonsoft.Json.Linq.JObject(), out errors);
        check(spec != null, "particle: shop template loads for stage audit");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            check(plan.Stages.Where(s => s.Id.StartsWith("db-freeze-"))
                      .All(s => s.Cosmetic) &&
                  plan.Stages.Where(s => s.Id.StartsWith("db-format-"))
                      .All(s => s.Cosmetic) &&
                  plan.Stages.Where(s => s.Id.StartsWith("ds-tab-") ||
                      s.Id.StartsWith("ds-print-") ||
                      s.Id.StartsWith("ds-band-"))
                      .All(s => s.Cosmetic),
                "particle: freeze/format/tab/print/banding stages cosmetic");
            check(plan.Stages.Where(s => s.Id.StartsWith("db-create-") ||
                      s.Id.StartsWith("db-validate-") ||
                      s.Id.StartsWith("db-fill-") ||
                      s.Id == "db-lists" || s.Id == "db-summary" ||
                      s.Id.StartsWith("ds-totals-") &&
                      !s.Id.StartsWith("ds-totals-style-"))
                      .All(s => !s.Cosmetic),
                "particle: create/validate/fill/totals/summary stay functional");
            var steps = plan.ToPlanSteps();
            check(steps.OfType<Newtonsoft.Json.Linq.JObject>()
                      .All(s => s["cosmetic"] != null),
                "particle: plan steps carry cosmetic flag");
        }

        // --- Invoke XML dialects parse instead of leaking ---
        var antml = ToolCallParser.Parse(
            "<antml:function_calls><antml:invoke name=\"build_database\">" +
            "<antml:parameter name=\"template\">shop</antml:parameter>" +
            "</antml:invoke></antml:function_calls>");
        check(antml != null && antml.Name == ToolNames.BuildDatabase &&
              antml.ArgumentsJson.Contains("shop"),
            "particle: antml invoke/parameter parses");
        var singleQuoted = ToolCallParser.Parse(
            "<invoke name='write_to_cell'><parameter name='sheet'>S</parameter>" +
            "<parameter name='address'>A1</parameter></invoke>");
        check(singleQuoted != null &&
              singleQuoted.Name == ToolNames.WriteToCell &&
              singleQuoted.ArgumentsJson.Contains("A1"),
            "particle: single-quoted invoke attributes parse");
        var unclosed = ToolCallParser.Parse(
            "حتماً:\n<invoke name=\"build_database\">" +
            "<parameter name=\"template\">shop</parameter>");
        check(unclosed != null && unclosed.Name == ToolNames.BuildDatabase,
            "particle: unclosed invoke salvages to end of reply");
        var unclosedFunction = ToolCallParser.Parse(
            "<function=write_to_cell>{\"sheet\":\"S\",\"address\":\"B2\",\"value\":5}");
        check(unclosedFunction != null &&
              unclosedFunction.Name == ToolNames.WriteToCell,
            "particle: unclosed function tag salvages");

        // --- Protocol markup never reaches user-visible text ---
        check(ToolCallParser.StripProtocolMarkup(
                  "Done.\n<function_calls><invoke name=\"x\">" +
                  "<parameter name=\"a\">1</parameter></invoke></function_calls>") == "Done.",
            "particle: strip invoke block, keep prose");
        check(ToolCallParser.StripProtocolMarkup(
                  "<antml:invoke name=\"build_database\">" +
                  "<antml:parameter name=\"template\">shop") == "",
            "particle: strip unclosed antml invoke to end");
        check(ToolCallParser.StripProtocolMarkup(
                  "```omnix_tool\n{\"tool\":\"write_to_cell\",\"args\":{}}\n```\nمتن") == "متن",
            "particle: strip omnix_tool fence, keep Dari prose");
        check(ToolCallParser.StripProtocolMarkup(
                  "Use <b>bold</b> and a < b in Excel.") ==
                  "Use <b>bold</b> and a < b in Excel.",
            "particle: ordinary markup/math text untouched");
        check(ToolCallParser.StripProtocolMarkup(null) == "" &&
              ToolCallParser.StripProtocolMarkup("") == "",
            "particle: strip null/empty safe");

        // --- ExecutionPlan waive semantics (pure, now compiled) ---
        var compiled = new OMNIX.Core.Agent.ExecutionPlan();
        compiled.Begin("build shop database", true);
        compiled.SubmitCompiled(new Newtonsoft.Json.Linq.JArray
        {
            new Newtonsoft.Json.Linq.JObject
            {
                ["id"] = "db-create", ["tool"] = "write_to_cell",
                ["args"] = new Newtonsoft.Json.Linq.JObject
                    { ["sheet"] = "S", ["address"] = "A1", ["value"] = 1 },
                ["checks"] = new Newtonsoft.Json.Linq.JArray
                    { new Newtonsoft.Json.Linq.JObject
                        { ["kind"] = "cell_value", ["sheet"] = "S",
                          ["address"] = "A1", ["value"] = 1 } },
                ["cosmetic"] = false
            },
            new Newtonsoft.Json.Linq.JObject
            {
                ["id"] = "db-freeze", ["tool"] = "format_range",
                ["args"] = new Newtonsoft.Json.Linq.JObject
                    { ["sheet"] = "S", ["address"] = "A1", ["bold"] = true },
                ["checks"] = new Newtonsoft.Json.Linq.JArray
                    { new Newtonsoft.Json.Linq.JObject
                        { ["kind"] = "format", ["sheet"] = "S",
                          ["address"] = "A1", ["bold"] = true } },
                ["cosmetic"] = true
            }
        }, OMNIX.Core.Context.HostType.Excel, null);
        compiled.WaiveStep("db-freeze");
        check(compiled.BeforeWrite(new ToolCall
              {
                  Name = "write_to_cell",
                  ArgumentsJson = "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":1}"
              }) == null,
            "particle: waived cosmetic step does not block functional step");
        var passHost = new PassHost();
        compiled.AfterWrite(passHost);
        check(compiled.Complete,
            "particle: functional passed + cosmetic waived = complete");

        var functionalWaive = new OMNIX.Core.Agent.ExecutionPlan();
        functionalWaive.Begin("build shop database", true);
        functionalWaive.SubmitCompiled(new Newtonsoft.Json.Linq.JArray
        {
            new Newtonsoft.Json.Linq.JObject
            {
                ["id"] = "db-create", ["tool"] = "write_to_cell",
                ["args"] = new Newtonsoft.Json.Linq.JObject
                    { ["sheet"] = "S", ["address"] = "A1", ["value"] = 1 },
                ["checks"] = new Newtonsoft.Json.Linq.JArray
                    { new Newtonsoft.Json.Linq.JObject
                        { ["kind"] = "cell_value", ["sheet"] = "S",
                          ["address"] = "A1", ["value"] = 1 } },
                ["cosmetic"] = false
            }
        }, OMNIX.Core.Context.HostType.Excel, null);
        functionalWaive.WaiveStep("db-create");
        check(!functionalWaive.Complete,
            "particle: waived functional step never completes plan");

        // --- Recovery-state NextAction (PlanRecoveryGatewayRegression) ---
        // Every plan state must give ONE state-specific next action;
        // self-execution means submit -> complete/report, never
        // "execute exactly this next accepted step" after completion.
        var noPlan = new OMNIX.Core.Agent.ExecutionPlan();
        noPlan.Begin("Write one into A1", true);
        check(noPlan.NextAction().Contains(
                  "submit_execution_plan BEFORE any write") &&
              !noPlan.NextAction().Contains("execute exactly"),
            "particle: no-plan next action is submit before write");
        var pendingPlan = new OMNIX.Core.Agent.ExecutionPlan();
        pendingPlan.Begin("Write one into A1", true);
        pendingPlan.SubmitCompiled(new Newtonsoft.Json.Linq.JArray
        {
            new Newtonsoft.Json.Linq.JObject
            {
                ["id"] = "recovery", ["tool"] = "write_to_cell",
                ["args"] = new Newtonsoft.Json.Linq.JObject
                    { ["sheet"] = "S", ["address"] = "A1", ["value"] = 1 },
                ["checks"] = new Newtonsoft.Json.Linq.JArray
                    { new Newtonsoft.Json.Linq.JObject
                        { ["kind"] = "cell_value", ["sheet"] = "S",
                          ["address"] = "A1", ["value"] = 1 } },
                ["cosmetic"] = false
            }
        }, OMNIX.Core.Context.HostType.Excel, null);
        check(pendingPlan.NextAction().Contains(
                  "execute exactly this next accepted step"),
            "particle: pending step next action executes that step");
        check(compiled.NextAction().Contains(
                  "OMNIX executed the accepted plan itself") &&
              compiled.NextAction().Contains("without repeating writes") &&
              !compiled.NextAction().Contains("execute exactly"),
            "particle: complete next action reports, never re-executes");
        check(functionalWaive.NextAction().Contains("NOT complete") &&
              !functionalWaive.NextAction().Contains("passed native checks. Report") &&
              functionalWaive.BeforeWrite(new ToolCall
              {
                  Name = "write_to_cell",
                  ArgumentsJson = "{\"sheet\":\"S\",\"address\":\"A1\",\"value\":1}"
              }).Contains("NOT complete") &&
              functionalWaive.Summary().Contains("waived_unverified"),
            "particle: waived functional state never claims completion");
        var notRequired = new OMNIX.Core.Agent.ExecutionPlan();
        notRequired.Begin("hello", false);
        check(notRequired.NextAction().Contains(
                  "invoke one documented Office tool"),
            "particle: not-required next action invokes a tool");
        pendingPlan.MarkApplying();
        check(pendingPlan.NextAction().Contains(
                  "verify_execution_plan before repairing step recovery") &&
              pendingPlan.NextAction().Contains(
                  "do not replay additive creation"),
            "particle: started step next action inspects before repair");

        // --- Source contracts: executor/gateway/builder/UI wiring ---
        string executor = Read("src", "OMNIX.Core", "Tools", "ToolExecutor.cs");
        check(executor.Contains("run.Outcome != StageRunOutcome.Completed") &&
              !executor.Contains("run.Warnings.Count > 0)\n                return PartialDatabase"),
            "particle: warnings do not pre-empt final VerifyAll");
        check(executor.Contains("Execution.WaiveStep(stage.Id)"),
            "particle: warned stage waived in execution plan");
        check(executor.Contains("verified += r.VerifiedWrites;") &&
              !executor.Contains("verified += Math.Max(r.VerifiedWrites"),
            "particle: submit-plan verified count is verified-only");
        check(executor.Contains("postconditionsPassed") &&
              executor.Contains("applied.AppliedButUnverified = !postconditionsPassed"),
            "particle: write verified only on POSTCONDITIONS PASSED");
        check(executor.Contains("result.AppliedWrites = completed;") &&
              executor.Contains("result.FailedWrites = 1;"),
            "particle: partial database reports honest write counts");

        string plan2 = Read("src", "OMNIX.Core", "Agent", "ExecutionPlan.cs");
        check(plan2.Contains("step.Remove(\"cosmetic\")") &&
              plan2.Contains("public void WaiveStep"),
            "particle: model cannot mark own step cosmetic; waive seam exists");

        string gateway = Read("src", "OMNIX.Core", "AiGateway", "AiGateway.cs");
        check(gateway.Contains("ToolCallParser.StripProtocolMarkup(response.Text") &&
              gateway.Contains("StripProtocolMarkup(fullResponse)"),
            "particle: gateway strips markup from final + non-streamed text");
        check(gateway.Contains("BuildSystemPrompt(null, null, agentMode)") &&
              gateway.Contains("hostAdapter.ReadContext(), agentMode, databaseBuild, request.UserTurn"),
            "particle: prompt uses request-snapshot mode, not live settings");
        check(gateway.Contains("lastWriteVerified") &&
              gateway.Contains("could not be verified by a subsequent Office read"),
            "particle: gateway enforces read-back for applied-but-unverified writes");
        check(gateway.Contains(
                  "liveSystemPrompt += \"\\n\" + NextActionOrEmpty(toolExecutor);") &&
              gateway.Contains(
                  "? \"\\n\" + NextActionOrEmpty(toolExecutor) : \"\")"),
            "particle: next action pinned at system tail + tool result");
        string acceptance = Read("build",
            "workspace-startup-acceptance.ps1");
        check(acceptance.Contains("CompletedPlanHint") &&
              acceptance.Contains("PrematureWriteHint") &&
              !acceptance.Contains("AcceptedStepHint"),
            "particle: PlanRecovery contract matches self-execution");

        string builder = Read("src", "OMNIX.Core", "Tools", "ExcelTableBuilder.cs");
        check(builder.Contains("TryCosmetic(created, area, \"TableStyle\"") &&
              builder.Contains("TryCosmetic(sheet, area, \"DisplayRightToLeft\"") &&
              builder.Contains("TryCosmetic(sheet, area, \"TabColor\""),
            "particle: table style/RTL/tab colour isolated like PageSetup");
        check(builder.Contains("LogCosmeticFailure(\"sheet_activation\""),
            "particle: completed build cannot fail in finally reveal");

        string chat = Read("src", "OMNIX.Core", "Ui", "Views", "ChatView.xaml.cs");
        check(chat.Contains("mode_save_failed_reverted") &&
              chat.Contains("LastSaveSucceeded"),
            "particle: failed mode save reverts selector, no silent flip");
        check(chat.Contains("FrameworkContentElement") &&
              chat.Contains("VisualTreeHelper.GetParent(current)"),
            "particle: FindAncestor walks content elements logically");

        // Name-shadowing trap scan: no x:Name may shadow a namespace
        // or core type used unqualified in code-behind (the
        // WorkspaceView.Settings compile break class).
        string[] shadowNames =
        {
            "Settings", "Tools", "Context", "Agent", "Localization",
            "Security", "Logging", "Excel", "Word", "PowerPoint",
            "Chat", "Views", "Database", "Gateway", "Markdown"
        };
        bool shadowFree = true;
        foreach (string view in new[]
                 { "ChatView.xaml", "SettingsView.xaml",
                   "WorkspaceView.xaml", "AboutView.xaml" })
        {
            string xaml = Read("src", "OMNIX.Core", "Ui", "Views", view);
            foreach (string name in shadowNames)
                if (xaml.Contains("x:Name=\"" + name + "\""))
                    shadowFree = false;
        }
        check(shadowFree,
            "particle: no x:Name shadows a namespace/core type");
    }
}
