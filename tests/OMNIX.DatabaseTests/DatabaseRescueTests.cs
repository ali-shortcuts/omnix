using System;
using System.IO;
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
        check(settings.ExecutionStepDelayMs == 250,
            "speed: legacy Normal migrated");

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
              gateway.Contains("TryResolveGuarded"),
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
        check(post.Contains("Planned sheet does not exist yet") &&
              !post.Contains("Worksheets[(string)c[\"sheet\"]]"),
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
              monitor.Contains("[\"detail\"] = CleanText(detail, 400)"),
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
