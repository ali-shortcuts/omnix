using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

// Bug-hunt lane A (agent loop) 0037: plan-step identity content
// collisions, phase-tracker clock/surrogate edges, StageRunner
// partial-state counting, standing-instruction resurrection, host
// guard bounds, skill-selection duplicates, plus source contracts
// for ExecutionPlan/ContextLimiter/RequestCoverage (not compiled
// into this test assembly: COM interop dependencies).
internal static class BughuntAgent0037Tests
{
    private static string Source(string relative)
    {
        string path = Path.Combine(Directory.GetCurrentDirectory(),
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static CompiledStage Stage(string id, string tool)
    {
        return new CompiledStage
        {
            Id = id, Tool = tool, Description = id, Args = new JObject()
        };
    }

    public static void Run(Action<bool, string> check)
    {
        // --- PlanStepIdentity: content strings are not addresses ---
        check(!PlanStepIdentity.Matches("write_to_cell",
                JObject.Parse("{\"sheet\":\"Data\",\"address\":\"A1\",\"value\":\"A1\"}"),
                "write_to_cell",
                JObject.Parse("{\"sheet\":\"Data\",\"address\":\"$a$1\",\"value\":\"$a$1\"}")),
            "agent0037: range-shaped cell content does not identity-match a different value");
        check(PlanStepIdentity.Matches("format_range",
                JObject.Parse("{\"sheet\":\"Data\",\"address\":\"$A$1:$B$4\"}"),
                "format_range",
                JObject.Parse("{\"sheet\":\"Data\",\"address\":\"a1:b4\"}")),
            "agent0037: address key still canonicalizes $/case");
        check(!PlanStepIdentity.Matches("write_to_cell",
                JObject.Parse("{\"rows\":[[\"B2\"]]}"),
                "write_to_cell",
                JObject.Parse("{\"rows\":[[\"$b$2\"]]}")),
            "agent0037: range-shaped row cell content stays distinct");
        check(!PlanStepIdentity.Matches("write_to_cell",
                JObject.Parse("{\"value\":0}"),
                "write_to_cell",
                JObject.Parse("{\"value\":1e-29}")),
            "agent0037: sub-decimal float does not identity-match zero");
        check(!PlanStepIdentity.Matches("write_to_cell",
                JObject.Parse("{\"value\":123456789012345678901234567890123456789}"),
                "write_to_cell",
                JObject.Parse("{\"value\":123456789012345678901234567890123456788}")),
            "agent0037: huge integers keep exact identity");

        // --- RequestPhaseTracker: surrogate-safe labels ---
        string emojiLabel = string.Concat(new string[12] { "word ","word ","word ","word ","word ","word ","word ","word ","word ","word ","word ","word " }) + "xyz" + "\U0001F600" + "tail";
        string safe = RequestPhaseTracker.Safe(emojiLabel, 64);
        check(safe.Length == 63 &&
              !char.IsHighSurrogate(safe[safe.Length - 1]),
            "agent0037: phase label truncation never splits a surrogate pair");
        var tracker = new RequestPhaseTracker();
        tracker.Transition("provider_request_sent");
        check(tracker.PhaseElapsedMs >= 0 && !tracker.HeartbeatDue(),
            "agent0037: default monotonic clock starts sane");

        // --- StageRunner: applied stage counted on Stop/failure ---
        var stopped = new StageRunner
        {
            Apply = stage => { },
            Verify = stage =>
            {
                throw new OperationCanceledException();
            }
        }.RunAsync(new List<CompiledStage> { Stage("s1", "format_range") })
            .GetAwaiter().GetResult();
        check(stopped.Outcome == StageRunOutcome.Stopped &&
              stopped.Completed == 0 && stopped.Applied == 1 && stopped.Verified == 0,
            "agent0037: Stop during verify reports applied-but-unverified stage");
        var verifyBoom = new StageRunner
        {
            Apply = stage => { },
            Verify = stage =>
            {
                throw new InvalidOperationException("read-back exploded");
            }
        }.RunAsync(new List<CompiledStage> { Stage("s2", "format_range") })
            .GetAwaiter().GetResult();
        check(verifyBoom.Outcome == StageRunOutcome.VerificationFailed &&
              verifyBoom.Completed == 0 && verifyBoom.Applied == 1,
            "agent0037: verify failure reports applied-but-unverified stage");
        var nullStage = new StageRunner { Apply = stage => { } }
            .RunAsync(new List<CompiledStage> { null })
            .GetAwaiter().GetResult();
        check(nullStage.Outcome == StageRunOutcome.Rejected &&
              nullStage.Completed == 0,
            "agent0037: null stage rejected, never crashes the runner");

        // --- StandingInstructions: clear + surrogate cap ---
        var map = new Dictionary<string, string> { { "EXCEL", "old" } };
        StandingInstructions.Set(map, "excel", "");
        check(StandingInstructions.For(map, "excel") == "" &&
              map.Count == 0,
            "agent0037: cleared standing instruction does not resurrect via casing");
        string capped = StandingInstructions.Normalize(
            new string('a', 1999) + "\U0001F600");
        check(capped.Length == 1999 &&
              !char.IsHighSurrogate(capped[capped.Length - 1]),
            "agent0037: standing instruction cap never splits a surrogate pair");

        // --- HostGuards: grid bounds + NaN ---
        check(!HostGuards.IsUnqualifiedRangeAddress("A0") &&
              !HostGuards.IsUnqualifiedRangeAddress("XFE1") &&
              !HostGuards.IsUnqualifiedRangeAddress("A1048577") &&
              !HostGuards.IsUnqualifiedRangeAddress("A$:A$") &&
              HostGuards.IsUnqualifiedRangeAddress("XFD1048576") &&
              HostGuards.IsUnqualifiedRangeAddress("$A:$A") &&
              HostGuards.IsUnqualifiedRangeAddress("$1:$1"),
            "agent0037: range guard enforces the real Excel grid");
        double dv;
        check(!HostGuards.TryParseDoubleArg("NaN", out dv) &&
              !HostGuards.TryParseDoubleArg("Infinity", out dv) &&
              HostGuards.TryParseDoubleArg("1.5", out dv) && dv == 1.5,
            "agent0037: double arg parser rejects NaN/Infinity spellings");

        // --- SkillSelector: duplicates + zero budget ---
        var dupA = new SkillPack
        {
            Id = "excel-database", Host = SkillHost.Excel,
            Triggers = new[] { "database", "database" }, Priority = 1
        };
        var dupB = new SkillPack
        {
            Id = "EXCEL-DATABASE", Host = SkillHost.Excel,
            Triggers = new[] { "database" }, Priority = 9
        };
        var other = new SkillPack
        {
            Id = "excel-formulas", Host = SkillHost.Excel,
            Triggers = new[] { "database" }, Priority = 0
        };
        var scored = SkillSelector.ScoreAll(
            new[] { dupA, dupB, other }, SkillHost.Excel, "database");
        check(scored.Count == 2 &&
              scored[0].Pack.Id == "EXCEL-DATABASE",
            "agent0037: duplicate skill ids consume one selection slot");
        check(SkillSelector.Select(new[] { dupA }, SkillHost.Excel,
                "database", null, 0).Count == 0,
            "agent0037: maxSkills=0 selects nothing");

        // --- Source contracts: ExecutionPlan state machine ---
        string plan = Source("src/OMNIX.Core/Agent/ExecutionPlan.cs");
        check(plan.Contains("[\"warning\"]=new JArray(_warningContinued)") &&
              plan.Contains("saved[\"warning\"]"),
            "agent0037: warning-continued steps survive checkpoint resume");
        check(plan.Contains("int stepLimit = append ? maxSteps") &&
              plan.Contains("maxSteps != PlanLimits.MaxModelPlanSteps"),
            "agent0037: replacement plan cannot bypass the initial step bound");
        check(plan.Contains("var step = NextPendingStep();\n                return step == null ? null : (string)step[\"id\"];"),
            "agent0037: NextPendingStepId is warning-aware");
        check(plan.Contains("if (call == null) return \"Invalid write arguments.\";"),
            "agent0037: BeforeWrite null call is rejected, not a crash");
        check(plan.Contains("identical step is still pending"),
            "agent0037: duplicate suppression spares an identical pending step");

        // --- Source contracts: ContextLimiter caps ---
        string limiter = Source(
            "src/OMNIX.Core/ContextLimiter/ContextLimiter.cs");
        check(limiter.Contains("0x0590 && c <= 0x08FF") &&
              limiter.Contains("dense / 2"),
            "agent0037: token estimator counts Persian/Arabic at dense-script rate");
        check(limiter.Contains("if (marker.Length > maxChars)"),
            "agent0037: summarizer marker never exceeds its own cap");
        check(limiter.Contains("UntrustedData.Wrap(\"NAMED RANGES\"") &&
              limiter.Contains("EstimateTokensBounded(selection,"),
            "agent0037: named ranges wrapped untrusted; selection estimate bounded");

        // --- Source contracts: RequestCoverage rewrite gate ---
        string coverage = Source("src/OMNIX.Core/Agent/RequestCoverage.cs");
        check(coverage.Contains("every line of the actual requested replacement text") &&
              coverage.Contains("an empty rewrite cannot be verified"),
            "agent0037: multiline/empty rewrite cannot bypass exact-text coverage");

        // --- Source contracts: RequireAddress mixed forms ---
        string capPlan = Source("src/OMNIX.Core/Context/ExcelCapabilityPlan.cs");
        // db0607: whole-column/row and oversized addresses passed
        // preview and threw at Apply (10,000-cell cap); RequireAddress
        // now enforces the same bounded ParseAddress as Apply.
        check(capPlan.Contains("return ParseAddress(raw, key).Columns;"),
            "agent0037: RequireAddress enforces bounded range like Apply");
    }
}
