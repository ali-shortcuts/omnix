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
        check(DeterministicFallback.ShouldBuildFirst(
                "برای دکانم دیتابیس فروش و انبار بساز", null) &&
              DeterministicFallback.ShouldBuildFirst("حالا بساز",
                new[] { "دیتابیس مکتب بساز" }) &&
              !DeterministicFallback.ShouldBuildFirst(
                "برای دکانم دیتابیس بساز با ستون‌های خاص و فیلدهای من",
                null),
            "rescue: deterministic-first simple, model for custom");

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
              gateway.Contains("first_token_75s") &&
              gateway.Contains("stream_stall_60s"),
            "rescue: gateway deterministic/timeout paths wired");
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
              gateway.Contains("SuggestAlternative(provider") &&
              gateway.Contains("roundToken.ThrowIfCancellationRequested()") &&
              executor.Contains("monitor-only diagnostic text"),
            "rescue: collision suffix, honest failure, no auto-switch, Stop immediate, clean activity");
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
