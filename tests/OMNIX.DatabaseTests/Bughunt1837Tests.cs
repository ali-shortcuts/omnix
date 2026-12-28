using System;
using System.IO;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Logging;

// Bughunt 1837 HIGH groups: monitor outcome loss, deterministic_build
// recorded as failure, corrupt-vs-lock history loss, USD/PKR money
// format, truncated XML partial write, update dead-end in open
// Office, stale settings test results. WPF/installer paths are
// source contracts (real Office/Windows unproven here).
public static class Bughunt1837Tests
{
    private static string ReadSource(string relative)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string path = Path.Combine(dir, relative);
            if (File.Exists(path)) return File.ReadAllText(path);
            dir = Path.GetDirectoryName(dir);
        }
        return "";
    }

    public static void Run(Action<bool, string> check)
    {
        check(RuntimeDiagnosticJournal.OutcomeOf("request_complete",
                  "outcome=failure;successfulWrites=0") == "failure",
            "1837: CompleteRequest failure outcome not lost");
        check(RuntimeDiagnosticJournal.OutcomeOf("deterministic_build",
                  "template=shop") == "success" &&
              RuntimeDiagnosticJournal.OutcomeOf("request_complete",
                  "outcome=success") == "success",
            "1837: deterministic_build is success, not failure");

        var fa = new DatabaseSpec { Language = "fa" };
        var en = new DatabaseSpec { Language = "en" };
        check(DesignSystem.NumberFormatFor(en, new DbField
                  { Key = "usd_amount", Label = "Amount (USD)", Type = "money" }) ==
                  DesignSystem.MoneyFormatUsdEn &&
              DesignSystem.NumberFormatFor(fa, new DbField
                  { Key = "pkr_amount", Label = "مبلغ کلدار", Type = "money" }) ==
                  DesignSystem.MoneyFormatPkrFa &&
              DesignSystem.NumberFormatFor(en, new DbField
                  { Key = "net", Label = "Amount after 10% discount", Type = "formula" }) ==
                  DesignSystem.MoneyFormatEn,
            "1837: USD/PKR/discount-amount money formats, cents kept");

        // Merged monitor lane superseded the original source
        // strings with stronger behaviour: a transient read
        // failure queues instead of quarantining/overwriting
        // history, and the deferred-info debounce flushes at
        // a 10s max age (was 30s), not only after quiet.
        string monitor = ReadSource("src/OMNIX.Core/Logging/BugMonitor.cs");
        DateTime now = DateTime.UtcNow;
        check(monitor.Contains("transientFailure") &&
              monitor.Contains("queue instead of writing") &&
              BugMonitor.DeferredFlushDue(
                  now.AddSeconds(-11), now, now) &&
              !BugMonitor.DeferredFlushDue(
                  now.AddSeconds(-5), now, now) &&
              BugMonitor.DeferredFlushDue(
                  now.AddSeconds(-5), now.AddSeconds(-2), now),
            "1837: file lock keeps history; debounce has max age");
        // deterministic_build maps to outcome=success in the
        // rich-event path (severity info follows from the
        // success outcome) and is not a failure status; the
        // old ternary string no longer exists in the merge.
        string journal = ReadSource(
            "src/OMNIX.Core/Logging/RuntimeDiagnosticJournal.cs");
        check(journal.Contains("status == \"deterministic_build\" ||") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "deterministic_build") &&
              RuntimeDiagnosticJournal.OutcomeOf(
                  "deterministic_build", null) == "success",
            "1837: deterministic_build not recorded as warning/failure");
        string gateway = ReadSource("src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("SalvagedTruncated write") &&
              gateway.Contains("call.SalvagedTruncated"),
            "1837: truncated salvaged write never auto-applies");
        string iss = ReadSource("installer/installer.iss");
        check(iss.Contains("function WaitForOfficeClose") &&
              iss.Contains("MB_RETRYCANCEL"),
            "1837: update waits for Office close with Retry, no dead-end");
        string settings = ReadSource(
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        check(settings.Contains("stale") &&
              settings.Contains("TestResultText.Text = \"\";") &&
              settings.Contains("_loadedApiKey"),
            "1837: external refresh clears stale Working, keeps loaded-key guard");
    }
}
