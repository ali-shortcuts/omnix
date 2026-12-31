using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Logging;

// Bug-hunt lane C 2026-12-22: monitor was blind to Ali's activity
// rules — header carried "· <op> · Ctrl+C" suffix, history stamps
// were hour-only ("HH"), Stop latency had no particle, buildStamp
// could collapse to "unknown". Guard + wiring pinned here.
internal static class ActivityMonitorGuardTests
{
    public static void Run(Action<bool, string> check)
    {
        const string wait = "Waiting for model";
        const string stop = "Stopping";
        check(ActivityMonitorGuard.HeaderViolation(wait, wait, stop) == "",
            "guard: waiting-only header legal");
        check(ActivityMonitorGuard.HeaderViolation(stop, wait, stop) == "",
            "guard: stopping header legal");
        check(ActivityMonitorGuard.HeaderViolation("", wait, stop) == "",
            "guard: terminal empty header legal");
        check(ActivityMonitorGuard.HeaderViolation("", wait, stop, true)
                == "header_empty_while_waiting" &&
              ActivityMonitorGuard.HeaderViolation(null, wait, stop, true)
                == "header_empty_while_waiting" &&
              ActivityMonitorGuard.HeaderViolation(wait, wait, stop, true)
                == "" &&
              ActivityMonitorGuard.HeaderViolation(stop, wait, stop, true)
                == "",
            "guard: empty header while waiting caught (activity showed nothing)");
        check(ActivityMonitorGuard.HeaderViolation(
                "Waiting for model · build_database · Ctrl+C", wait, stop)
                == "header_suffix_after_waiting",
            "guard: header suffix caught (real pre-fix bug)");
        check(ActivityMonitorGuard.HeaderViolation(
                "Still waiting for the provider...", wait, stop)
                == "header_forbidden_waiting_text",
            "guard: still-waiting text caught");
        check(ActivityMonitorGuard.HeaderViolation(
                "انتظار مدل", "انتظار مدل", "در حال توقف") == "",
            "guard: fa waiting-only header legal");

        check(ActivityMonitorGuard.IsFullTimeStamp("16:37:05"),
            "guard: HH:mm:ss stamp legal");
        check(!ActivityMonitorGuard.IsFullTimeStamp("16"),
            "guard: hour-only stamp caught (real pre-fix bug)");
        check(!ActivityMonitorGuard.IsFullTimeStamp("24:00:00") &&
              !ActivityMonitorGuard.IsFullTimeStamp("16:60:00") &&
              !ActivityMonitorGuard.IsFullTimeStamp(null),
            "guard: invalid stamps rejected");

        check(ActivityMonitorGuard.FirstOutOfOrder(
                new List<long> { 0, 5, 5, 900 }) == -1,
            "guard: chronological (equal ok)");
        check(ActivityMonitorGuard.FirstOutOfOrder(
                new List<long> { 0, 900, 5 }) == 2,
            "guard: out-of-order index found");
        check(ActivityMonitorGuard.FirstOutOfOrder(null) == -1,
            "guard: null history safe");

        check(ActivityMonitorGuard.StopLatencyVerdict(200) == "ok" &&
              ActivityMonitorGuard.StopLatencyVerdict(-5) == "ok",
            "guard: immediate stop ok");
        check(ActivityMonitorGuard.StopLatencyVerdict(2000) == "warning" &&
              ActivityMonitorGuard.StopLatencyVerdict(9000) == "error",
            "guard: slow stop warn/error");

        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "Switch provider?") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                "a usable alternative exists") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                "Waiting for model"),
            "guard: switch-provider wording caught, waiting clean");

        // Wiring: ChatView must actually emit the particles and use
        // the full stamp; no switch dialog text in chat/controller.
        string root = FindRoot();
        string chat = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs"));
        check(!chat.Contains("ExecutionText") &&
              chat.Contains("ExecutionElapsed") &&
              chat.Contains("headerShown=False"),
            "guard: chat seconds only, no header/status line (v0.3)");
        check(chat.Contains("activity_chronology") &&
              chat.Contains("stop_latency") &&
              chat.Contains("ActivityDisplay(activityId,"),
            "guard: ChatView emits chronology/stop/display particles");
        check(chat.Contains("ToString(\"HH:mm:ss\",") &&
              !chat.Contains("ToString(\"HH\")"),
            "guard: history stamp is HH:mm:ss, never hour-only");
        check(!chat.Contains("+ \" · Ctrl+C\"") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(chat),
            "guard: no Ctrl+C header suffix, no switch dialog in ChatView");
        string controller = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs"));
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(controller) &&
              !controller.Contains("MessageBox.Show"),
            "guard: no switch dialog / MessageBox in controller");
        string monitor = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Logging/BugMonitor.cs"));
        // mon2137d26: scope to BuildStamp itself; other
        // identity fallbacks legitimately return
        // "unknown" elsewhere in the file.
        int stampAt = monitor.IndexOf(
            "private static string BuildStamp()",
            StringComparison.Ordinal);
        string stampBody = stampAt < 0 ? ""
            : monitor.Substring(stampAt,
                Math.Min(2000, monitor.Length - stampAt));
        check(stampAt >= 0 &&
              !stampBody.Contains("return \"unknown\"") &&
              stampBody.Contains("_cachedBuildStamp"),
            "guard: buildStamp never collapses to unknown, cached");
        string training = File.ReadAllText(Path.Combine(root,
            "docs/monitor-training-vsto-pitfalls.jsonl"));
        int lines = 0;
        foreach (string line in training.Split('\n'))
            if (line.Trim().Length > 0)
            { lines++; check(line.Contains("learn.microsoft.com"),
                "guard: training record has official source"); }
        check(lines == 8, "guard: 8 VSTO pitfall training records");
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName,
                    "src/OMNIX.Core/Logging/BugMonitor.cs")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
