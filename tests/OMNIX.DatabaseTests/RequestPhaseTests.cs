using System;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

internal static class RequestPhaseTests
{
    public static void Run(Action<bool,string> check)
    {
        long now = 1000;
        var t = new RequestPhaseTracker(() => now);
        t.SetProvider("Kilo Gateway", "model-x");
        now += 250;
        string d = t.Transition("provider_request_sent", "round=1 api_key=SECRET https://x.example/y");
        check(d.Contains("phase=provider_request_sent") && d.Contains("previousElapsedMs=250"), "phase: transition elapsed recorded");
        check(d.Contains("waitingFor=provider_first_token"), "phase: exact waiting-for reason");
        check(!d.Contains("SECRET") && !d.Contains("x.example"), "phase: detail redacted");
        check(d.Contains("provider=Kilo Gateway") && d.Contains("model=model-x"), "phase: provider/model resolved");
        now += 9999; check(!t.HeartbeatDue(), "phase: heartbeat not early");
        now += 1; check(t.HeartbeatDue(), "phase: heartbeat due at 10s");
        check(RequestPhaseTracker.NormalizePhase("waiting") == "provider_request_sent", "phase: legacy waiting maps");
        check(RequestPhaseTracker.NormalizePhase("apply") == "stage_execution", "phase: legacy apply maps");
        foreach (string phase in RequestPhaseTracker.KnownPhases)
            check(RequestPhaseTracker.WaitingFor(phase).Length > 0, "phase: waiting-for " + phase);
        // Terminal-state class: every ending clears waiting/heartbeat.
        check(RequestPhaseTracker.NormalizePhase("incomplete") == "incomplete",
            "phase: incomplete is a real phase, not context_read");
        foreach (string terminal in new[] {
                     "complete","failed","cancelled","timeout","incomplete" })
        {
            var tt = new RequestPhaseTracker(() => now);
            tt.Transition("provider_request_sent");
            now += 60000;
            string td = tt.Transition(terminal, "request_end");
            check(RequestPhaseTracker.IsTerminalPhase(terminal) &&
                  RequestPhaseTracker.WaitingFor(terminal) == "none" &&
                  td.Contains("waitingFor=none"),
                "phase: terminal waits for nothing " + terminal);
            now += 60000;
            check(!tt.HeartbeatDue(),
                "phase: terminal heartbeat stopped " + terminal);
            check(!ExecutionSpeed.IsStillWaiting(terminal,
                      TimeSpan.FromSeconds(60)),
                "phase: terminal never still-waiting " + terminal);
        }
        check(ExecutionSpeed.IsStillWaiting("provider_request_sent",
                  TimeSpan.FromSeconds(25)) &&
              ExecutionSpeed.IsStillWaiting("first_token",
                  TimeSpan.FromSeconds(25)) &&
              !ExecutionSpeed.IsStillWaiting("stage_execution",
                  TimeSpan.FromSeconds(60)),
            "phase: still-waiting covers provider phases only");
        // A repair/failover round may follow a terminal tool phase.
        var rt = new RequestPhaseTracker(() => now);
        rt.Transition("failed"); rt.Transition("provider_request_sent");
        now += 10000;
        check(rt.HeartbeatDue(), "phase: heartbeat resumes on repair round");
        // Source wiring: bounds + heartbeat + exact live label.
        string root = Directory.GetCurrentDirectory();
        string gw = File.ReadAllText(Path.Combine(root, "src/OMNIX.Core/AiGateway/AiGateway.cs"));
        check(gw.Contains("AddSeconds(45)") && gw.Contains("first_token") && gw.Contains("ReportPhaseHeartbeat"), "phase: gateway first-token bound + heartbeat wired");
        string te = File.ReadAllText(Path.Combine(root, "src/OMNIX.Core/Tools/ToolExecutor.cs"));
        check(te.Contains("ribbon=") && te.Contains("tool=") && te.Contains("request_phase") && te.Contains("office_reveal"), "phase: live tool/ribbon + monitor wired");
        string chat = File.ReadAllText(Path.Combine(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs"));
        check(chat.Contains("ClearExecutionStatus()") &&
              chat.Contains("ExecutionText.Text = \"\"") &&
              chat.Contains("ExecutionElapsed.Text = \"\"") &&
              chat.Contains("_executionProviderLabel = \"\"") &&
              chat.Contains("_executionGeneration") &&
              chat.Contains("IsTerminalExecutionPhase"),
            "phase: composer terminal clear + stale-generation guard wired");
        string controller = File.ReadAllText(Path.Combine(root, "src/OMNIX.Core/Ui/WorkspaceController.cs"));
        check(controller.Contains("terminalPhase = \"cancelled\"") &&
              controller.Contains("ErrorCode.TIMEOUT ? \"timeout\"") &&
              controller.Contains("? \"incomplete\" : \"complete\"") &&
              controller.Contains("ReportRequestPhase(terminalPhase, \"request_end\")"),
            "phase: every request outcome reports its terminal phase");
        string ds = File.ReadAllText(Path.Combine(root, "src/OMNIX.Core/Agent/Database/DesignSystem.cs"));
        check(ds.Contains("JValue.CreateNull()"), "phase: design numberFormat true JSON null at source");
        string iss = File.ReadAllText(Path.Combine(root, "installer/installer.iss"));
        check(iss.Contains("RemoveTreeWithRetry") &&
              iss.Contains("{userappdata}\\OMNIX") &&
              iss.Contains("{localappdata}\\OMNIX") &&
              !iss.Contains("{appdata}"),
            "uninstall: complete AppData removal with valid Inno constants");
        var allowedInno = new System.Collections.Generic.HashSet<string> {
            "app","cmd","commonpf32","commonpf64","group","localappdata",
            "sys","tmp","uninstallexe","userappdata","userprograms" };
        foreach (Match m in Regex.Matches(iss, @"\{([a-zA-Z0-9_]+)\}"))
            check(allowedInno.Contains(m.Groups[1].Value),
                "installer: valid Inno constant {" + m.Groups[1].Value + "}");
        check(!iss.Contains("Also remove OMNIX settings"), "uninstall: no keep-settings prompt");
    }
}
