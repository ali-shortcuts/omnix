using System;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor completeness (Ali, 2026-12-21): every relevant event carries
// tsUtc + tsLocal with milliseconds, seq/session/trace, durationMs,
// category/operation/status/host/Office and a concise redacted summary;
// the summary counts events, names the last failure and attributes wait
// phases. Privacy: no prompts, document content or keys. Also pins the
// PR #213 Windows-compile root class so it cannot silently return.
internal static class MonitorCoverageTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "installer", "installer.iss")) &&
                File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "installer", "installer.iss")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        SchemaAndSummary(check);
        AliBugFileParticles(check);
        SourceCoverage(check);
        CompileRootClass(check);
    }

    private static void SchemaAndSummary(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-monitor-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0.19328.20158";
            BugMonitor.CurrentTraceId = "trace-monitor-1";

            check(BugMonitor.RecordStructured("info", "ui", "ui_click",
                "on_send", "ui/ui_click on_send", "mode=agent", 0, null,
                "Excel", "16.0.19328.20158", BugMonitor.CurrentTraceId, true),
                "monitor: structured ui event recorded");
            check(BugMonitor.RecordStructured("info", "performance",
                "request_phase", "waiting_provider",
                "performance/request_phase waiting_provider durationMs=4200",
                "phase=waiting_provider; waitingFor=provider", 4200, null,
                "Excel", "16.0.19328.20158", BugMonitor.CurrentTraceId, true),
                "monitor: wait-phase event recorded");
            check(BugMonitor.RecordStructured("warning", "tool",
                "tool_execute_end", "failed",
                "tool/tool_execute_end failed tool=build_database durationMs=900",
                "status=failed; tool=build_database; api_key=sk-" + "monitorcanary123456",
                900, null, "Excel", "16.0.19328.20158",
                BugMonitor.CurrentTraceId, true),
                "monitor: failure event recorded");
            check(BugMonitor.FlushPending(), "monitor: coalesced events flush");

            string text = File.ReadAllText(BugMonitor.BugFilePath);
            check(!text.Contains("sk-" + "monitorcanary"),
                "monitor: key canary redacted before disk");
            JObject doc;
            using (var reader = new JsonTextReader(new StringReader(text))
                { DateParseHandling = DateParseHandling.None })
                doc = JObject.Load(reader);
            var events = (JArray)doc["events"];
            check(events.Count >= 3, "monitor: events persisted");
            var utcMs = new Regex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$");
            var localMs = new Regex(
                @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}[+-]\d{2}:\d{2}$");
            foreach (JObject ev in events)
            {
                check(utcMs.IsMatch((string)ev["tsUtc"] ?? ""),
                    "monitor: tsUtc millisecond precision");
                check(localMs.IsMatch((string)ev["tsLocal"] ?? ""),
                    "monitor: tsLocal millisecond precision with offset");
                check(ev["seq"] != null && (long)ev["seq"] > 0,
                    "monitor: seq present");
                check(!string.IsNullOrEmpty((string)ev["sessionId"]),
                    "monitor: sessionId present");
                check(!string.IsNullOrEmpty((string)ev["traceId"]),
                    "monitor: traceId always present");
                check(ev["durationMs"] != null, "monitor: durationMs present");
                check(!string.IsNullOrEmpty((string)ev["category"]) &&
                      !string.IsNullOrEmpty((string)ev["operation"]) &&
                      !string.IsNullOrEmpty((string)ev["status"]),
                    "monitor: category/operation/status present");
                check(!string.IsNullOrEmpty((string)ev["summary"]) &&
                      ((string)ev["summary"]).Length <= 240,
                    "monitor: concise summary present");
                check(ev["host"] != null && ev["officeVersion"] != null,
                    "monitor: host/officeVersion present");
            }

            JObject summary = (JObject)doc["summary"];
            check(summary != null && (int)summary["eventCount"] == events.Count,
                "monitor: summary eventCount matches");
            check(summary["byCategory"] != null &&
                  summary["byOperation"] != null &&
                  summary["byStatus"] != null &&
                  summary["bySeverity"] != null,
                "monitor: summary counts by category/operation/status/severity");
            check((int)summary["failureCount"] >= 1,
                "monitor: summary failureCount");
            JObject lastFailure = (JObject)summary["lastFailure"];
            check(lastFailure != null &&
                  (string)lastFailure["operation"] == "tool_execute_end" &&
                  utcMs.IsMatch((string)lastFailure["tsUtc"] ?? "") &&
                  localMs.IsMatch((string)lastFailure["tsLocal"] ?? ""),
                "monitor: summary lastFailure with exact timestamps [" +
                  (lastFailure == null ? "null"
                      : lastFailure["operation"] + " " +
                        ("" + lastFailure["tsUtc"]).Replace("-", "/") + " " +
                        ("" + lastFailure["tsLocal"]).Replace("-", "/")) +
                  "]");
            check(summary["waitPhaseMs"] != null &&
                  (long)summary["waitPhaseMs"]["provider"] == 4200,
                "monitor: summary wait-phase attribution");
            JArray slowest = (JArray)summary["slowestEvents"];
            check(slowest != null && slowest.Count >= 1 &&
                  (long)slowest[0]["durationMs"] == 4200,
                "monitor: summary slowest events");
            check(summary["durationMsByCategory"] != null &&
                  (long)summary["totalDurationMs"] >= 5100,
                "monitor: summary duration totals");
            check(!string.IsNullOrEmpty((string)summary["firstTsUtc"]) &&
                  !string.IsNullOrEmpty((string)summary["lastTsUtc"]),
                "monitor: summary first/last timestamps");

            // Structured errors carry the same schema.
            string line = LogRedactor.StructuredError("Excel", "16.0",
                "provider_call", "InvalidOperationException", -2147467259,
                "failed api_key=sk-" + "errorcanary123456", "stack");
            JObject err;
            using (var reader = new JsonTextReader(new StringReader(line))
                { DateParseHandling = DateParseHandling.None })
                err = JObject.Load(reader);
            check(utcMs.IsMatch((string)err["tsUtc"] ?? "") &&
                  localMs.IsMatch((string)err["tsLocal"] ?? "") &&
                  (string)err["category"] == "error" &&
                  (string)err["status"] == "failed" &&
                  err["durationMs"] != null &&
                  !line.Contains("sk-errorcanary"),
                "monitor: structured error schema + redaction");

            // Sendable report carries the structured runtime tail.
            JObject report = BugMonitor.BuildSendableReport();
            check(report["logTails"] != null &&
                  report["logTails"]["runtimeEvents"] != null &&
                  !string.IsNullOrEmpty((string)report["generatedLocal"]),
                "monitor: report runtimeEvents tail + generatedLocal");
        }
        finally
        {
            BugMonitor.CurrentTraceId = null;
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // Particles Ali's 2026-12-21 bug files proved missing: activity
    // emitted but never shown rendered, database stage terminal
    // outcome, provider exception type, Enter-send/eye clicks, and
    // programmatic-click floods evicting evidence from the cap.
    private static void AliBugFileParticles(Action<bool, string> check)
    {
        check(RuntimeDiagnosticJournal.CategoryOf("activity") == "activity" &&
              RuntimeDiagnosticJournal.CategoryOf("activity_display") == "activity" &&
              RuntimeDiagnosticJournal.CategoryOf("database_stage") == "stage",
            "monitor: activity not buried in general");
        foreach (string status in new[]
        {
            "incomplete_visible", "plan_submit_failed_visible",
            "verification_failed", "apply_failed", "final_verify_failed",
            "reject", "not_shown", "provider_error"
        })
            check(RuntimeDiagnosticJournal.IsFailureStatus(status),
                "monitor: failure status " + status);
        check(!RuntimeDiagnosticJournal.IsFailureStatus("success") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("apply") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("shown"),
            "monitor: success statuses stay info");
        check(RuntimeDiagnosticJournal.FailureReason("reason=HTTP 404") ==
                "reason=HTTP 404",
            "monitor: FailureReason never doubles reason=");

        string root = RepoRoot();
        if (root != null)
        {
            string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
            check(chat.Contains("ActivityDisplay(activityId,") &&
                  chat.Contains("\"shown\"") &&
                  chat.Contains("\"not_shown\"") &&
                  chat.Contains("detailsVisible=") &&
                  chat.Contains("on_send_enter"),
                "monitor: activity shown/not_shown + Enter-send recorded");
            string settings = Read(root,
                "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
            check(settings.Contains("on_api_key_eye"),
                "monitor: api-key eye click recorded (no key)");
            string executor = Read(root, "src/OMNIX.Core/Tools/ToolExecutor.cs");
            check(executor.Contains("verification_failed") &&
                  executor.Contains("failedStageId=") &&
                  executor.Contains("final_verify_failed") &&
                  executor.Contains("_lastActivityMonitorKey"),
                "monitor: stage terminal outcome + activity dedupe");
            string report = Read(root,
                "src/OMNIX.Core/Logging/DiagnosticReport.cs");
            check(report.Contains("\"activity_display\"") &&
                  report.Contains("\"database_stage\"") &&
                  report.Contains("\"ui_click\"") &&
                  report.Contains("\"not_shown\"") &&
                  report.Contains("\"verification_failed\""),
                "monitor: export whitelist keeps new particles");
            string gateway = Read(root, "src/OMNIX.Core/AiGateway/AiGateway.cs");
            check(!gateway.Contains("\"; reason=\" +"),
                "monitor: provider error reason not doubled");
        }

        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-monitor-particles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0.19328.20158";
            // Programmatic flood: 5 reference_changed in <1s = 1 event,
            // suppressed count rides the next real click.
            RuntimeDiagnosticJournal.Ui("on_particle_probe");
            for (int i = 0; i < 5; i++)
                RuntimeDiagnosticJournal.Ui("reference_changed");
            RuntimeDiagnosticJournal.Ui("on_send_enter");
            RuntimeDiagnosticJournal.ActivityDisplay("shown",
                "phase=provider_request_sent;lines=1;detailsVisible=True;" +
                "statusRowVisible=True;headerShown=True;userCollapsed=False");
            RuntimeDiagnosticJournal.ActivityDisplay("not_shown",
                "reason=stale_generation;phase=apply;generation=3");
            RuntimeDiagnosticJournal.Event("database_stage", "build_database",
                "verification_failed", null, null,
                "stage=1/160;completed=0;failedStageId=db-lists");
            RuntimeDiagnosticJournal.ExceptionEvent("provider_call_end", null,
                "exception", 12, new InvalidOperationException("secret-ish"));
            check(BugMonitor.FlushPending(), "monitor: particle events flush");
            string text = File.ReadAllText(BugMonitor.BugFilePath);
            JObject doc;
            using (var reader = new JsonTextReader(new StringReader(text))
                { DateParseHandling = DateParseHandling.None })
                doc = JObject.Load(reader);
            var events = (JArray)doc["events"];
            int reference = 0;
            bool suppressed = false, shown = false, notShown = false,
                stageFailed = false, exceptionType = false;
            foreach (JObject ev in events)
            {
                string op = (string)ev["operation"];
                string status = (string)ev["status"];
                string detail = (string)ev["detail"] ?? "";
                if (op == "ui_click" && status == "reference_changed")
                    reference++;
                if (detail.Contains("suppressedRepeats=4")) suppressed = true;
                if (op == "activity_display" && status == "shown" &&
                    (string)ev["category"] == "activity" &&
                    detail.Contains("detailsVisible=True")) shown = true;
                if (op == "activity_display" && status == "not_shown" &&
                    (string)ev["severity"] == "warning") notShown = true;
                if (op == "database_stage" &&
                    status == "verification_failed" &&
                    (string)ev["severity"] == "warning" &&
                    detail.Contains("failedStageId=db-lists")) stageFailed = true;
                if (op == "provider_call_end" &&
                    detail.Contains("type=InvalidOperationException") &&
                    !detail.Contains("secret-ish")) exceptionType = true;
            }
            check(reference == 1 && suppressed,
                "monitor: reference_changed flood deduped + counted");
            check(shown && notShown,
                "monitor: activity_display shown/not_shown persisted");
            check(stageFailed, "monitor: stage terminal failure persisted");
            check(exceptionType,
                "monitor: provider exception type, no message");
            check((int)doc["summary"]["failureCount"] >= 3,
                "monitor: summary counts new failure particles");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void SourceCoverage(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "monitor: repo root located");
        if (root == null) return;

        string journal = Read(root,
            "src/OMNIX.Core/Logging/RuntimeDiagnosticJournal.cs");
        foreach (string category in new[]
        {
            "install", "uninstall", "startup", "ribbon", "pane", "ui",
            "settings", "provider", "model", "skill", "plan",
            "confirmation", "stage", "reveal", "verify", "undo",
            "performance", "tool", "request"
        })
            check(journal.Contains("return \"" + category + "\""),
                "monitor: journal category " + category);
        check(journal.Contains("[\"tsLocal\"]") &&
              journal.Contains("[\"seq\"]") &&
              journal.Contains("[\"sessionId\"]") &&
              journal.Contains("[\"summary\"]") &&
              journal.Contains("[\"durationMs\"]") &&
              journal.Contains("[\"officeVersion\"]"),
            "monitor: journal event schema fields");
        check(journal.Contains("RecordStructured"),
            "monitor: journal persists structured events");

        // UI clicks: every view records its handlers.
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string workspace = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string about = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        check(Count(chat, "RuntimeDiagnosticJournal.Ui(") >= 30,
            "monitor: chat UI clicks recorded");
        check(Count(settings, "RuntimeDiagnosticJournal.") >= 15,
            "monitor: settings UI/provider/model actions recorded");
        check(Count(workspace, "RuntimeDiagnosticJournal.Ui(") >= 9,
            "monitor: workspace tabs/templates/reference recorded");
        check(Count(about, "RuntimeDiagnosticJournal.Ui(") >= 10,
            "monitor: about actions recorded");
        check(bubble.Contains("copy_message") &&
              bubble.Contains("citation_click") &&
              bubble.Contains("journal_accept") &&
              bubble.Contains("journal_reject"),
            "monitor: bubble copy/citation/undo clicks recorded");
        check(chat.Contains("template_selected") &&
              !chat.Contains("templateId=\" + captured.Prompt"),
            "monitor: template id recorded, prompt never recorded");

        // Settings/provider/model phases with durations, ids only.
        string diag = Read(root,
            "src/OMNIX.Core/AiGateway/ProviderDiagnostics.cs");
        check(diag.Contains("\"detect_models\"") &&
              diag.Contains("\"test_models\"") &&
              diag.Contains("\"model_probe\""),
            "monitor: detect/test/probe phases recorded");
        check(settings.Contains("settings_save") &&
              settings.Contains("settings_provider_changed") &&
              settings.Contains("settings_model_changed"),
            "monitor: settings save/provider/model recorded");

        // Ribbon + pane in all three hosts.
        foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
        {
            string ribbon = Read(root,
                "src/OMNIX." + host + "/OmnixRibbon.cs");
            check(ribbon.Contains("ribbon_open_workspace") &&
                  ribbon.Contains("ribbon_open_settings"),
                "monitor: " + host + " ribbon clicks recorded");
            string pane = Read(root,
                "src/OMNIX." + host + "/" + host + "TaskPaneService.cs");
            check(pane.Contains("pane_visibility"),
                "monitor: " + host + " pane visibility recorded");
        }

        // Installer/uninstall: ms local timestamps + structured fields,
        // complete-removal sweep still last (nothing logged after it).
        string installer = Read(root, "installer/installer.iss");
        check(installer.Contains("hh:nn:ss.zzz"),
            "monitor: installer millisecond timestamps");
        check(installer.Contains("BugCategory") &&
              installer.Contains("\"summary\":\"") &&
              installer.Contains("\"durationMs\":0"),
            "monitor: installer structured event fields");
        int sweep = installer.LastIndexOf(
            "RemoveTreeWithRetry(ExpandConstant('{localappdata}')",
            StringComparison.Ordinal);
        check(sweep > 0 &&
              installer.IndexOf("InstallLog(", sweep,
                  StringComparison.Ordinal) < 0,
            "monitor: no logging after complete-uninstall sweep");
    }

    private static void CompileRootClass(Action<bool, string> check)
    {
        string root = RepoRoot();
        if (root == null) return;
        string diag = Read(root,
            "src/OMNIX.Core/AiGateway/ProviderDiagnostics.cs");
        check(diag.Contains("using OMNIX.Core.Storage;"),
            "ci213: ProviderDiagnostics keeps Storage using (ChatTurn/ChatRole)");
        string gateway = Read(root, "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(!gateway.Contains("ex.Code ??"),
            "ci213: no ?? on non-nullable ErrorCode");
        string executor = Read(root, "src/OMNIX.Core/Tools/ToolExecutor.cs");
        check(executor.Contains("(ErrorCode?)omnix.Code"),
            "ci213: ErrorCode ternary cast for C# 7.3");
        foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
        {
            string pane = Read(root,
                "src/OMNIX." + host + "/" + host + "TaskPaneService.cs");
            check(!pane.Contains("ClampPaneWidth"),
                "ci213: " + host + " dead ClampPaneWidth removed");
        }
        string harness = Read(root,
            "tools/provider-diagnostics-acceptance.ps1");
        check(harness.Contains("DetectModelsCoreAsync") &&
              harness.Contains("ProbeModelCoreAsync") &&
              !harness.Contains("ProbeOmnixToolCallingAsync"),
            "ci213: provider harness uses current diagnostics API");
        string startup = Read(root,
            "build/workspace-startup-acceptance.ps1");
        check(startup.Contains("ProbeModelCoreAsync") &&
              !startup.Contains("ProbeOmnixToolCallingAsync"),
            "ci213: startup harness uses current probe API");
    }

    private static int Count(string text, string needle)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }
        return count;
    }
}
