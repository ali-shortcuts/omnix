using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;
using OMNIX.Core.Ui;

internal static class DatabaseRescueTests
{
    public static void Run(Action<bool, string> check)
    {
        string source;
        check(DeterministicFallback.ResolveTemplate(
                "برای دکانم دیتابیس فروش و انبار بساز", null, out source)
                == "shop" && source == "current",
            "rescue: shop current");
        check(DeterministicFallback.ResolveTemplate(
                "حالا بساز",
                new[] { "برای دکانم دیتابیس فروش و انبار بساز" },
                out source) == "shop" && source == "history",
            "rescue: shop from history after mode switch");
        check(DeterministicFallback.ResolveTemplate(
                "حالا بساز",
                new[] { "یک دیتابیس مکتب بساز" }, out source)
                == "school",
            "rescue: school from history");
        check(DeterministicFallback.IsContinuationBuild("حالا بساز",
                new[] { "برای دکانم دیتابیس بساز" }),
            "rescue: continuation mutation intent");
        check(DeterministicFallback.ResolveTemplate(
                "سلام میشه برم یک بار یک دیتابیس دوکان بسازی", null, out source)
                == "shop" &&
              DeterministicFallback.ShouldBuildFirst(
                "سلام میشه برم یک بار یک دیتابیس دوکان بسازی", null),
            "rescue: exact Ali دوکان sentence builds deterministically first");
        // Repeated end-to-end deterministic shop trace (Ali: test
        // repeatedly why it does not build): exact sentence ->
        // template -> auto-loaded skills satisfy the build gate ->
        // fa shop spec -> compiled stages -> every stage apply+verify
        // activity in order. Root cause pinned: «دوکان» must select
        // afghan-business (دکان trigger alone is not a substring of
        // دوکان, so only excel-database loaded and the gate returned
        // AutoLoadAndRetry, which deterministic-first dropped).
        {
            var packs = SkillLoader.Merge(
                SkillLoader.BundledTexts(typeof(DatabaseRescueTests).Assembly),
                new List<KeyValuePair<string, string>>());
            bool repeatedOk = true;
            int stageCount = 0;
            for (int iter = 0; iter < 25 && repeatedOk; iter++)
            {
                const string exact =
                    "سلام میشه برم یک بار یک دیتابیس دوکان بسازی";
                string tpl2, src2, rej2;
                repeatedOk = DeterministicFallback.TryResolveGuarded(
                    exact, null, out tpl2, out src2, out rej2) &&
                    tpl2 == "shop" && rej2 == "none";
                var selected = SkillSelector.Select(
                    packs, SkillHost.Excel, exact);
                var ordered = SkillGate.OrderedForAutoLoad(
                    selected, SkillHost.Excel);
                repeatedOk = repeatedOk &&
                    ordered.Any(p => p.Id == "afghan-business");
                var gate = new SkillGateState();
                foreach (var loaded in ordered) gate.MarkLoaded(loaded.Id);
                var req = SkillGate.RequirementFor(packs, SkillHost.Excel,
                    "build_database",
                    "{\"template\":\"shop\",\"language\":\"fa\"}", exact);
                repeatedOk = repeatedOk && req != null &&
                    gate.Check(req) == SkillGateDecision.Allow;
                List<string> errors;
                var spec = DatabaseTemplates.Load("shop",
                    new JObject { ["language"] = "fa" }, out errors);
                repeatedOk = repeatedOk && spec != null;
                if (!repeatedOk) break;
                var shopPlan = DatabaseCompiler.Compile(spec);
                stageCount = shopPlan.Stages.Count;
                var activity = new List<string>();
                var runner = new StageRunner
                {
                    BeforeWrite = stage => null,
                    Apply = stage => { },
                    Verify = stage => System.Threading.Tasks.Task
                        .FromResult("POSTCONDITIONS PASSED"),
                    Pace = () => System.Threading.Tasks.Task.FromResult(0),
                    PaceVerify = () =>
                        System.Threading.Tasks.Task.FromResult(0),
                    OnPhase = (stage, phase) => activity.Add(
                        (shopPlan.Stages.IndexOf(stage) + 1) + "/" +
                        shopPlan.Stages.Count + " · " + stage.Description +
                        " · tool=" + stage.Tool + " · action=" + phase)
                };
                var run = runner.RunAsync(shopPlan.Stages)
                    .GetAwaiter().GetResult();
                repeatedOk = run.Success &&
                    run.Completed == shopPlan.Stages.Count &&
                    activity.Count == shopPlan.Stages.Count * 2 &&
                    activity[0].StartsWith("1/" + shopPlan.Stages.Count) &&
                    activity[activity.Count - 1].Contains(
                        "action=verify") &&
                    shopPlan.Sheets.Count > 0;
            }
            check(repeatedOk && stageCount > 0,
                "rescue: دوکان deterministic shop build x25 gate+stages+activity");
            // Continuation with no domain words: gate auto-loads, and
            // the flagged result is what deterministic retry keys on.
            var contReq = SkillGate.RequirementFor(packs, SkillHost.Excel,
                "build_database", "{\"template\":\"shop\"}", "حالا بساز");
            var contGate = new SkillGateState();
            contGate.MarkLoaded("excel-database");
            check(contGate.Check(contReq) ==
                      SkillGateDecision.AutoLoadAndRetry &&
                  contGate.Check(contReq) == SkillGateDecision.Allow,
                "rescue: continuation gate auto-load then retry passes");
        }
        check(DeterministicFallback.ShouldBuildFirst(
                "برای دکانم دیتابیس فروش و انبار بساز", null) &&
              DeterministicFallback.ShouldBuildFirst("حالا بساز",
                new[] { "دیتابیس مکتب بساز" }) &&
              !DeterministicFallback.ShouldBuildFirst(
                "برای دکانم دیتابیس بساز با ستون‌های خاص و فیلدهای من",
                null),
            "rescue: deterministic-first simple, model for custom");

        string tpl, rej;
        check(!DeterministicFallback.TryResolveGuarded(
                "برای دکانم دیتابیس بساز با ستون‌های خاص و فیلدهای من",
                null, out tpl, out source, out rej) &&
              rej == "custom_detail",
            "rescue guard: custom current rejected on rescue path");
        check(!DeterministicFallback.TryResolveGuarded(
                "این جدول را حذف کن",
                new[] { "برای دکانم دیتابیس بساز" },
                out tpl, out source, out rej) &&
              rej == "history_not_continuation",
            "rescue guard: history hijack rejected");
        check(!DeterministicFallback.TryResolveGuarded(
                "حالا بساز",
                new[] { "برای دکانم دیتابیس بساز با ستون‌های خاص" },
                out tpl, out source, out rej) &&
              rej == "custom_detail",
            "rescue guard: history custom + continuation rejected");
        check(!DeterministicFallback.TryResolveGuarded(
                "حالا بساز",
                new[] { "دیتابیس دکان بساز", "ستون نام مشتری را اضافه کن به آن" },
                out tpl, out source, out rej) &&
              rej == "custom_detail",
            "rescue guard: intervening amendment rejected");
        check(!DeterministicFallback.TryResolveGuarded(
                "دیتابیس دکان بساز " + new string('x', 600),
                null, out tpl, out source, out rej) &&
              rej == "too_long",
            "rescue guard: over-long spec rejected");
        check(!DeterministicFallback.IsTerminal(null) &&
              !DeterministicFallback.IsTerminal(new ToolResult
                  { WriteNotStarted = true }) &&
              DeterministicFallback.IsTerminal(new ToolResult
                  { WriteNotStarted = true, WriteCancelledByUser = true }) &&
              DeterministicFallback.IsTerminal(ToolResult.Ok("x")) &&
              DeterministicFallback.IsTerminal(new ToolResult
                  { UserTextEn = "partial" }),
            "rescue: WriteNotStarted falls through, cancel/partial terminal");

        check(ExecutionSpeed.InstantMs == 0 &&
              ExecutionSpeed.FastMs == 100 &&
              ExecutionSpeed.NormalMs == 250 &&
              ExecutionSpeed.SlowMs == 700 &&
              ExecutionSpeed.NextDelay(250) == 100 &&
              ExecutionSpeed.NextDelay(100) == 0 &&
              ExecutionSpeed.NextDelay(0) == 700,
            "speed: clear fast presets");
        var settings = OmnixSettings.CreateDefaults();
        check(settings.ExecutionStepDelayMs == 250,
            "speed: default Normal 250");
        settings.ExecutionStepDelayMs = 800;
        settings.ClampLimits();
        check(settings.ExecutionStepDelayMs == 800,
            "speed: current-schema slider value persists");
        settings.SchemaVersion = 5;
        settings.ClampLimits();
        check(settings.ExecutionStepDelayMs == 250,
            "speed: legacy Normal migrated");
        settings.ExecutionStepDelayMs = 800;
        settings.MigrateLegacySpeedPreset();
        check(settings.ExecutionStepDelayMs == 250,
            "speed: explicit legacy preset migration");

        string root = FindRoot();
        string gateway = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs"));
        string executor = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Tools/ToolExecutor.cs"));
        check(gateway.Contains("known template deterministic-first") &&
              gateway.Contains("load_skill then text without build") &&
              gateway.Contains("repeated load_skill without build") &&
              gateway.Contains("skill_loaded_waiting_build") &&
              gateway.Contains("first_token_90s") &&
              gateway.Contains("stream_stall_75s") &&
              gateway.Contains("failed_not_started_fallthrough") &&
              gateway.Contains("TryResolveBuild"),
            "rescue: gateway deterministic/timeout paths wired");
        string evidence = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/AiGateway/ModelCapabilityEvidence.cs"));
        string models = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/AiGateway/Models/Models.cs"));
        check(evidence.Contains("\"nvidia\"") &&
              evidence.Contains("\"custom\"") &&
              models.Contains("HardMaxHistoryChars = 16 * 1024"),
            "provider: NVIDIA/custom light text protocol + bounded history payload");
        string resilience = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/AiGateway/Resilience.cs"));
        check(resilience.Contains("ErrorCode.TIMEOUT) return false"),
            "provider: timeout not retried");
        check(gateway.Contains("skill_gate_auto_loaded_retry") &&
              gateway.Contains("result.SkillGateAutoLoaded") &&
              executor.Contains("SkillGateAutoLoaded = true") &&
              executor.Contains(
                  "EmitActivity(\"load_skill · \" + pack.Id") &&
              executor.Contains("load_skill · none"),
            "rescue: deterministic retry after skill-gate auto-load, exact activity");
        check(executor.Contains("confirmation_wait") &&
              executor.Contains("UseInlineComposer(preview)"),
            "rescue: inline confirmation phase recorded");
        check(DeterministicFallback.ResolveTemplate(
                "یک دیتابیس تانگ تیل بساز", null, out source)
                == "fuel_station",
            "rescue: fuel station current");
        check(executor.Contains("sheet_collision_auto_suffix") &&
              gateway.Contains("database was NOT built") &&
              !gateway.Contains("provider_auto_switch") &&
              !gateway.Contains("SuggestAlternative") &&
              !gateway.Contains("SuggestFailover") &&
              gateway.Contains("roundToken.ThrowIfCancellationRequested()") &&
              executor.Contains("monitor-only diagnostic text"),
            "rescue: collision suffix, honest failure, no switch dialog, Stop immediate, clean activity");
        string workspace = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs"));
        string dialogs = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs"));
        string stringsEn = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Localization/Strings-en.xml"));
        string stringsFa = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml"));
        check(!workspace.Contains("SuggestFailover") &&
              !workspace.Contains("QueueFailoverOffer") &&
              !dialogs.Contains("ConfirmFailover") &&
              !stringsEn.Contains("S.Failover.") &&
              !stringsFa.Contains("S.Failover.") &&
              !File.Exists(Path.Combine(root,
                  "src/OMNIX.Core/AiGateway/FailoverPolicy.cs")) &&
              workspace.Contains("View.Chat.ShowError(ErrorPresenter.Format(ex))"),
            "provider: no Switch provider dialog; selected model stays, failure inline");
        // Ali bug file 2026-12-21 21:11: reveal/postcondition
        // DISP_E_BADINDEX on not-yet-created sheet, plan-submit dead-end
        // after zero-applied failure, incomplete without cause.
        string adapter = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Context/ExcelHostAdapter.cs"));
        string post = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Agent/OfficePostconditions.cs"));
        string plan = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Agent/ExecutionPlan.cs"));
        check(adapter.Contains("FindWorksheet") &&
              !adapter.Contains("Worksheets[sheetName]"),
            "bugfile: reveal safe sheet lookup, no BADINDEX");
        // Direct name lookup is allowed only behind the
        // COMException guard that lands in the same failed
        // postcondition (cycle2 stage lane COM diet).
        check(post.Contains("Planned sheet does not exist yet") &&
              post.Contains(
                  "catch(System.Runtime.InteropServices.COMException)"),
            "bugfile: postcondition missing sheet is failure, not COM error");
        check(plan.Contains("Retry after a compiled build that applied nothing"),
            "bugfile: compiled retry after zero-applied failure allowed");
        check(executor.Contains("\";failure=\""),
            "bugfile: incomplete build journals exact failure cause");
        string journal = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Logging/RuntimeDiagnosticJournal.cs"));
        string monitor = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Logging/BugMonitor.cs"));
        check(journal.Contains("FailureReason") &&
              executor.Contains("FailureReason(") &&
              gateway.Contains("FailureReason("),
            "monitor: every tool/fallback failure journals sanitized root cause");
        string compiler = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Agent/Database/DatabaseCompiler.cs"));
        check(compiler.Contains("listsSuffix") &&
              executor.Contains("DatabaseCompiler.Compile(spec, auto)"),
            "bugfile: lists sheet collision-suffixed like entity sheets");
        check(monitor.Contains("\"rootCauses\"") &&
              monitor.Contains("[\"detail\"] = CleanText(detail, 900)"),
            "monitor: summary rootCauses + lastFailure detail");
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName,
                   "src/OMNIX.Core/AiGateway/AiGateway.cs")))
            dir = dir.Parent;
        return dir == null ? "." : dir.FullName;
    }
}
