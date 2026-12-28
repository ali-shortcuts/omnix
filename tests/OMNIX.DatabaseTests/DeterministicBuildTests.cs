using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Ali bug file omnix-bugs-301d04e0: database never built with any
// model (Nemotron finish_length x2, Qwen text-only x3, deterministic
// not_eligible/no_template x6). Deterministic build must succeed
// regardless of model text/length/tool behaviour: template, novel
// compose, or generic compose — never a dead end.
public static class DeterministicBuildTests
{
    private static DeterministicBuild Resolve(string text,
        string[] history, bool persian, bool rescue, out string guard)
    {
        DeterministicBuild build;
        DeterministicFallback.TryResolveBuild(text, history, persian,
            rescue, out build, out guard);
        return build;
    }

    private static bool SpecCompiles(DeterministicBuild build)
    {
        if (build == null || build.Args == null) return false;
        if (build.Kind == "template")
        {
            List<string> errors;
            var spec = DatabaseTemplates.Load(build.Template,
                (JObject)build.Args.DeepClone(), out errors);
            return spec != null && spec.Entities.Count > 0;
        }
        var specToken = build.Args["spec"] as JObject;
        if (specToken == null) return false;
        var parseErrors = new List<string>();
        var parsed = DatabaseSpecParser.Parse(specToken, parseErrors);
        if (parsed == null || parsed.Entities.Count == 0) return false;
        var plan = DatabaseCompiler.Compile(parsed);
        return plan != null && plan.Stages != null &&
            plan.Stages.Count > 0;
    }

    public static void Run(Action<bool, string> check)
    {
        string guard;
        var generic = Resolve("دیتابیس بساز", null, true, true, out guard);
        check(generic != null && generic.Kind == "generic" &&
              SpecCompiles(generic),
            "detbuild: generic Persian request builds generic compose");
        var generic2 = Resolve("یک دیتابیس کامل برایم بساز", null, true,
            false, out guard);
        check(generic2 != null && generic2.Kind == "generic",
            "detbuild: complete generic request deterministic-first");
        var genericEn = Resolve("build a database", null, false, true,
            out guard);
        check(genericEn != null && genericEn.Kind == "generic" &&
              SpecCompiles(genericEn),
            "detbuild: generic English request builds");
        var shop = Resolve("دیتابیس دوکان بساز", null, true, true,
            out guard);
        check(shop != null && shop.Kind == "template" &&
              shop.Template == "shop" && SpecCompiles(shop),
            "detbuild: shop template still resolves");
        var novel = Resolve("دیتابیس خیاطی بساز", null, true, true,
            out guard);
        check(novel != null && novel.Kind != "generic" &&
              SpecCompiles(novel),
            "detbuild: novel domain composes, not generic");
        var gov = Resolve("دیتابیس دفتر نقدی و عریضه بساز", null, true,
            true, out guard);
        check(gov != null && SpecCompiles(gov),
            "detbuild: government register request builds");
        var historyBuild = Resolve("دیتابیس بساز",
            new[] { "برای دوکانم میخواهم" }, true, true, out guard);
        check(historyBuild != null && SpecCompiles(historyBuild),
            "detbuild: history domain + generic build resolves");
        var continuation = Resolve("حالا بساز",
            new[] { "دیتابیس دوکان" }, true, true, out guard);
        check(continuation != null && SpecCompiles(continuation),
            "detbuild: continuation with history domain builds");
        // Custom detail: model first, rescue always buildable.
        string custom =
            "دیتابیس دوکان بساز با ستون‌های نام مشتری، شماره تماس، " +
            "آدرس دقیق، تاریخ تولد، جنسیت و یادداشت خصوصی هر مشتری";
        var customFirst = Resolve(custom, null, true, false, out guard);
        var customRescue = Resolve(custom, null, true, true, out guard);
        check(customFirst == null && customRescue != null &&
              SpecCompiles(customRescue),
            "detbuild: custom detail model-first, rescue builds");
        check(Resolve("دیتابیس چیست؟", null, true, true, out guard) == null &&
              !DeterministicFallback.IsDatabaseBuildRequest(
                  "دیتابیس چیست؟", null),
            "detbuild: question is not a build request");
        check(!DeterministicFallback.IsDatabaseBuildRequest(
                  "این سلول را فرمت کن", null) &&
              !DeterministicFallback.IsDatabaseBuildRequest(
                  "دیتابیس نساز", null),
            "detbuild: generic mutation / negative not hijacked");
        check(!DeterministicFallback.EligibleBuild(AgentMode.Ask,
                  "Excel", true, false, generic) &&
              DeterministicFallback.EligibleBuild(AgentMode.Plan,
                  "Excel", true, false, generic) &&
              DeterministicFallback.EligibleBuild(AgentMode.Edit,
                  "Excel", true, false, generic) &&
              !DeterministicFallback.EligibleBuild(AgentMode.Edit,
                  "Word", true, false, generic) &&
              !DeterministicFallback.EligibleBuild(AgentMode.Edit,
                  "Excel", true, true, generic),
            "detbuild: eligibility ask/plan/edit/host/writeAttempted");
        check(DeterministicFallback.ShouldBuildFirst(
                  "دیتابیس بساز", null),
            "detbuild: generic builds deterministic-first in Edit");

        // Gateway wiring: immediate rescue, no repair-round burn.
        string root = FindRoot();
        string gateway = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs"));
        check(gateway.Contains("finish_length before any write") &&
              gateway.Contains("malformed tool arguments") &&
              gateway.Contains("tool not whitelisted") &&
              gateway.Contains("task budget exhausted without a write") &&
              gateway.Contains("duplicate tool call breaker") &&
              gateway.Contains("TryResolveBuild") &&
              gateway.Contains("DeterministicRescue = true"),
            "detbuild: gateway immediate rescue on every model failure");
        check(gateway.Contains("truncated_empty") &&
              gateway.Contains("empty_response") &&
              gateway.Contains("reasoningChars=") &&
              gateway.Contains("response.HttpStatus"),
            "detbuild: empty/truncated honesty + provider particles");
        string executor = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Tools/ToolExecutor.cs"));
        check(executor.Contains("!call.DeterministicRescue") &&
              executor.Contains("spec_exhausted_rescue"),
            "detbuild: executor rescue bypasses model spec budget");

        // --- Monitor gaps from the same bug file ---
        check(LogRedactor.RedactForExport(
                  "status=skill_loaded_waiting_build phase=skill_load")
                  .Contains("skill_loaded_waiting_build"),
            "monitor: redactor keeps skill status (sk false positive)");
        check(!LogRedactor.RedactForExport(
                  "key=sk-" + "abcdefgh12345678")
                  .Contains("sk-" + "abcdefgh12345678"),
            "monitor: redactor still redacts real sk key");
        check(RuntimeDiagnosticJournal.IsFailureStatus("runtime_failure") &&
              RuntimeDiagnosticJournal.IsFailureStatus("finish_length") &&
              RuntimeDiagnosticJournal.IsFailureStatus("text_without_write") &&
              RuntimeDiagnosticJournal.IsFailureStatus("not_eligible") &&
              RuntimeDiagnosticJournal.IsFailureStatus("partial") &&
              RuntimeDiagnosticJournal.IsFailureStatus("bounded_limit") &&
              RuntimeDiagnosticJournal.IsTerminalFailure(
                  "request_complete", "runtime_failure"),
            "monitor: failure statuses classified, terminal is error");
        string chatView = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs"));
        check(chatView.Contains("FrameworkContentElement") &&
              chatView.Contains("content.Parent"),
            "monitor: FindAncestor handles Paragraph (dispatcher crash)");
        string bugMonitor = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Logging/BugMonitor.cs"));
        check(bugMonitor.Contains("RecordRich") &&
              bugMonitor.Contains("installErrors") &&
              bugMonitor.Contains("auditElapsed"),
            "monitor: rich fields, root-cause evidence, audit duration");
    }

    private static string FindRoot()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir, "README.md")) &&
                Directory.Exists(Path.Combine(dir, "src")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return Directory.GetCurrentDirectory();
    }
}
