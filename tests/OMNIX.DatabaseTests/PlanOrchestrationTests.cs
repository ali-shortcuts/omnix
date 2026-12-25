using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Plan-executor / orchestration bug-hunt lane (2026-12-22 18:07):
// additive compiled stages were replayed by StageRunner retry/repair
// (conditional-format rules duplicate per apply), verification-warning
// stages were counted as "verified", build_database/update settings
// could hide inside a model plan and bypass plan verification, an
// identical verified Word/PowerPoint segment could be resubmitted and
// duplicated, AfterWrite hid earlier-step regressions behind PASSED,
// and weak-model mistyped plan fields crashed with cast/overflow
// exceptions instead of clean plan rejections.
internal static class PlanOrchestrationTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static CompiledStage Stage(string id, string tool,
        string capability = null)
    {
        return new CompiledStage
        {
            Id = id,
            Tool = tool,
            Description = id,
            Args = capability == null ? new JObject()
                : new JObject { ["capability"] = capability }
        };
    }

    private static StageRunResult Run(StageRunner runner,
        params CompiledStage[] stages)
    {
        return runner.RunAsync(new List<CompiledStage>(stages))
            .GetAwaiter().GetResult();
    }

    public static void Run(Action<bool, string> check)
    {
        // --- replay safety classification ---
        check(!StageRunner.IsReplaySafe(Stage("a", "create_data_table")),
            "plan-orch: sheet creation is never replay-safe");
        check(!StageRunner.IsReplaySafe(Stage("b",
                "execute_office_capability", "conditional.formula")),
            "plan-orch: conditional.formula adds a rule per apply, not replay-safe");
        check(!StageRunner.IsReplaySafe(Stage("c",
                "execute_office_capability", "conditional.cell_value")),
            "plan-orch: conditional.cell_value is not replay-safe");
        check(!StageRunner.IsReplaySafe(Stage("d",
                "execute_office_capability", "chart.create")),
            "plan-orch: unknown/additive capability fails closed");
        check(!StageRunner.IsReplaySafe(Stage("e",
                "execute_office_capability")),
            "plan-orch: capability stage without capability fails closed");
        check(StageRunner.IsReplaySafe(Stage("f", "format_range")) &&
              StageRunner.IsReplaySafe(Stage("g",
                  "execute_office_capability", "range.fill_down")) &&
              StageRunner.IsReplaySafe(Stage("h",
                  "execute_office_capability", "validation.list")) &&
              StageRunner.IsReplaySafe(Stage("i",
                  "execute_office_capability", "window.freeze_panes")),
            "plan-orch: exact overwrites and compiled design stages stay replay-safe");

        // --- additive stage: apply failure is not retried ---
        int cfApplies = 0;
        var cfFail = Run(new StageRunner
        {
            Apply = stage =>
            {
                cfApplies++;
                throw new InvalidOperationException("COM busy after Add");
            },
            Verify = stage => Task.FromResult("POSTCONDITIONS PASSED")
        }, Stage("band", "execute_office_capability", "conditional.formula"));
        check(cfApplies == 1 &&
              cfFail.Outcome == StageRunOutcome.ApplyFailed &&
              cfFail.Verified == 0,
            "plan-orch: additive stage failure applied exactly once (no duplicate rule)");

        // --- additive stage: verification failure is not repair-replayed ---
        int cfRepairApplies = 0;
        var cfWarn = Run(new StageRunner
        {
            Apply = stage => { cfRepairApplies++; },
            Verify = stage => Task.FromResult(
                "CHANGE APPLIED, POSTCONDITIONS FAILED: no_errors")
        }, Stage("band2", "execute_office_capability", "conditional.formula"));
        check(cfRepairApplies == 1 && cfWarn.Warnings.Count == 1 &&
              cfWarn.Completed == 1 && cfWarn.Verified == 0 &&
              !cfWarn.Success,
            "plan-orch: additive stage not repair-replayed; warning stage completed but not verified");

        // --- replay-safe stage still gets retry + repair, attempts marked ---
        int fmtApplies = 0, marks = 0, verifies = 0;
        var fmt = Run(new StageRunner
        {
            MarkApplying = () => { marks++; },
            Apply = stage =>
            {
                fmtApplies++;
                if (fmtApplies == 1)
                    throw new InvalidOperationException("transient COM busy");
            },
            Verify = stage => Task.FromResult(
                ++verifies == 1
                    ? "CHANGE APPLIED, POSTCONDITIONS FAILED"
                    : "POSTCONDITIONS PASSED")
        }, Stage("fmt", "format_range"));
        check(fmt.Success && fmtApplies == 3 && fmt.Verified == 1 &&
              fmt.Completed == 1 && marks == 3,
            "plan-orch: replay-safe stage retries, repairs, verifies; every apply marks an attempt");

        // --- verified count separates warning stages in a mixed run ---
        var mixed = Run(new StageRunner
        {
            Apply = stage => { },
            Verify = stage => Task.FromResult(stage.Id == "warn"
                ? "CHANGE APPLIED, POSTCONDITIONS FAILED"
                : "POSTCONDITIONS PASSED")
        }, Stage("ok1", "format_range"),
           Stage("warn", "execute_office_capability", "conditional.formula"),
           Stage("ok2", "format_range"));
        check(mixed.Completed == 3 && mixed.Verified == 2 &&
              mixed.Warnings.Count == 1 && !mixed.Success,
            "plan-orch: mixed run reports 2 verified of 3 completed, not 3 verified");

        // --- no verifier: applied is never counted verified ---
        var unverified = Run(new StageRunner { Apply = stage => { } },
            Stage("nv", "format_range"));
        check(unverified.Completed == 1 && unverified.Verified == 0,
            "plan-orch: null verifier counts applied, never verified");

        // --- weak-model tool-call shapes (parser) ---
        var flat = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"sheet\":\"Data\"," +
            "\"address\":\"B2\",\"value\":5}");
        check(flat != null && flat.Name == "write_to_cell" &&
              flat.ArgumentsJson.Contains("\"sheet\":\"Data\"") &&
              flat.ArgumentsJson.Contains("\"value\":5"),
            "plan-orch: flattened tool args are kept, not discarded to {}");
        var nullArgs = ToolCallParser.Parse(
            "{\"tool\":\"read_selection\",\"args\":null}");
        // Missing args key entirely (fenced weak-model shape) is
        // the same as args:null; it used to NullReferenceException
        // in ParseJsonObject (CI workspace-startup Prelude).
        var missingArgs = ToolCallParser.Parse(
            "```omnix_tool {\"tool\":\"read_selection\"}```");
        check(nullArgs != null && nullArgs.ArgumentsJson == "{}" &&
              missingArgs != null &&
              missingArgs.Name == "read_selection" &&
              missingArgs.ArgumentsJson == "{}",
            "plan-orch: args:null/missing means no arguments, not malformed");
        // PlanRecoveryGatewayRegression root cause: args:[] on a
        // WRITE tool was silently normalized to {}, skipping the
        // gateway protocol-repair turn (JSON OBJECT) and reaching
        // the plan gate half-specified. Write/submit empty args
        // stay malformed verbatim; read tools keep {}.
        var emptyWrite = ToolCallParser.Parse(
            "```omnix_tool\n{\"tool\":\"write_to_cell\",\"args\":[]}\n```");
        check(emptyWrite != null && emptyWrite.ArgumentsJson == "[]",
            "plan-orch: write args:[] stays malformed for protocol repair");
        var nullWrite = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\",\"args\":null}");
        var missingWrite = ToolCallParser.Parse(
            "{\"tool\":\"write_to_cell\"}");
        check(nullWrite != null && nullWrite.ArgumentsJson == "null" &&
              missingWrite != null &&
              missingWrite.ArgumentsJson == "null",
            "plan-orch: write args:null/missing stays malformed for protocol repair");
        var emptySubmit = ToolCallParser.Parse(
            "{\"tool\":\"submit_execution_plan\",\"args\":[]}");
        check(emptySubmit != null && emptySubmit.ArgumentsJson == "[]",
            "plan-orch: submit args:[] stays malformed for protocol repair");
        var emptyRead = ToolCallParser.Parse(
            "{\"tool\":\"read_selection\",\"args\":[]}");
        check(emptyRead != null && emptyRead.ArgumentsJson == "{}",
            "plan-orch: read args:[] means no arguments");
        // Logging Replace-to-sink audit (CodeQL cleartext storage):
        // slice helpers preserve semantics without Replace results.
        check(OMNIX.Core.Logging.LogRedactor.RemoveChars(
                  "a\0b-c", '\0', '-') == "abc" &&
              OMNIX.Core.Logging.LogRedactor.ReplaceChar(
                  "a;b;c", ';', ',') == "a,b,c" &&
              OMNIX.Core.Logging.LogRedactor.RemoveChars(
                  "clean", '\0') == "clean",
            "plan-orch: log slice helpers strip/replace exactly");
        var smart = ToolCallParser.Parse(
            "{\u201ctool\u201d:\u201cread_selection\u201d,\u201cargs\u201d:{}}");
        check(smart != null && smart.Name == "read_selection",
            "plan-orch: smart-quoted tool call parses");
        var single = ToolCallParser.Parse(
            "{'tool':'write_to_cell','args':{'sheet':'Data','value':'a\\'b'}}");
        check(single == null || single.Name == "write_to_cell",
            "plan-orch: single-quoted tool call does not crash the parser");
        var singleSimple = ToolCallParser.Parse(
            "{'tool':'read_selection','args':{}}");
        check(singleSimple != null && singleSimple.Name == "read_selection",
            "plan-orch: single-quoted tool call parses");

        // --- breaker warn cycles cannot loop forever ---
        var breaker = new DuplicateCallBreaker();
        Func<DuplicateCallDecision> repeatWrite = () =>
            breaker.Check("write_to_cell", "{\"sheet\":\"S\"}", true);
        Action readOnce = () =>
        {
            breaker.Check("read_selection", "{}", false);
            breaker.NoteOutcome("read_selection", "{}", false,
                ToolCallOutcome.ExecutedSuccess);
        };
        breaker.Check("write_to_cell", "{\"sheet\":\"S\"}", true);
        breaker.NoteOutcome("write_to_cell", "{\"sheet\":\"S\"}", true,
            ToolCallOutcome.ExecutedSuccess);
        var cycle = new List<DuplicateCallDecision>();
        for (int i = 0; i < 3; i++)
        {
            cycle.Add(repeatWrite());
            readOnce();
        }
        check(cycle[0] == DuplicateCallDecision.WarnBlock &&
              cycle[1] == DuplicateCallDecision.WarnBlock &&
              cycle[2] == DuplicateCallDecision.Trip,
            "plan-orch: warn-read-warn-read-warn trips instead of looping to the segment bound");

        // --- source contracts for COM-bound plan machinery ---
        string root = RepoRoot();
        check(root != null, "plan-orch: repo root located");
        if (root == null) return;
        string plan = Read(root, "src/OMNIX.Core/Agent/ExecutionPlan.cs");
        string executor = Read(root, "src/OMNIX.Core/Tools/ToolExecutor.cs");
        string coverage = Read(root, "src/OMNIX.Core/Agent/RequestCoverage.cs");

        check(plan.Contains("tool == ToolNames.BuildDatabase") &&
              plan.Contains("tool == ToolNames.UpdateOmnixSettings"),
            "plan-orch: build_database/update_omnix_settings rejected as plan steps");
        check(plan.Contains("identical to the segment just verified") &&
              plan.Contains("SegmentIdentity"),
            "plan-orch: identical verified segment resubmission rejected (no duplicate paragraphs/slides)");
        check(plan.Contains("earlier applied step(s) regressed") &&
              plan.Contains("previouslyPassed"),
            "plan-orch: AfterWrite reports earlier-step regression instead of false PASSED");
        check(plan.Contains("earlierApplied") &&
              plan.Contains("_currentStepId"),
            "plan-orch: later stage may progress past an applied-but-unverified stage, current step tracked");
        check(plan.Contains("Truthy(plan[\"append\"])") &&
              plan.Contains("ex is OverflowException"),
            "plan-orch: mistyped append/uniqueName and huge check numbers rejected cleanly, no cast crash");
        check(executor.Contains("pendingSteps.Count") &&
              !executor.Contains("Math.Min(stage + 6, Execution.PendingStepCalls().Count)"),
            "plan-orch: submit-plan progress label uses captured total, never reversed range");
        check(executor.Contains("run.Verified") &&
              executor.Contains("stages verified ("),
            "plan-orch: partial-build report quotes verified count separately from applied");
        string gateway = Read(root, "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("protocolRepairTurns = 0") &&
              gateway.Contains("successfulWrites, failedWrites, \"malformed_tool_args\""),
            "plan-orch: protocol repair budget resets on progress; terminal counts are real");
        check(gateway.Contains("droppedNames") &&
              gateway.Contains("deferredToolNote = null;"),
            "plan-orch: parallel dropped calls named; deferred note never goes stale");
        check(executor.Contains("WriteNotStarted = applied == 0") &&
              executor.Contains("result.AppliedWrites = completed"),
            "plan-orch: partial plan/database writes counted, never claimed not-started");
        check(plan.Contains("Validate first, clear after") &&
              plan.Contains("\"validation.list\""),
            "plan-orch: rejected compiled plan keeps prior guards; resume replayable set shared");
        check(executor.Contains("TruncateSheet(originalSheets[i], auto)") &&
              executor.Contains("Sheet names collide after suffixing"),
            "plan-orch: long sheet names auto-suffix; suffix collisions rejected before preview");
        string citations = Read(root,
            "src/OMNIX.Core/Agent/Database/CellCitation.cs");
        check(citations.Contains("db-aggregate-fill-"),
            "plan-orch: aggregate formula cited only after aggregate fill stage");
        check(coverage.Contains("private static string Str(JToken token)"),
            "plan-orch: request coverage tolerates mistyped weak-model fields");
    }
}
