using System;
using System.IO;

// Lane UI/installer bug hunt 2026-12-25 01:37 Kabul.
// Source contracts for Pascal/WPF surfaces that cannot run on
// Linux: bounded installer tools + focus re-home spots.
internal static class BughuntUi0137Dec25Tests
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

    private static bool Has(string text, string needle)
    {
        return text.IndexOf(needle, StringComparison.Ordinal) >= 0;
    }

    private static int Count(string text, string needle)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(needle, at,
                    StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }
        return count;
    }

    private static int CountKeys(string xml)
    {
        return Count(xml, "x:Key=\"");
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0137d25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Installer Exec timeouts (suspected backlog): only the
        // PowerShell helpers were bounded; tasklist/find, the
        // Authenticode check, schtasks, certutil (x6) and attrib
        // used raw ewWaitUntilTerminated, so one wedged tool hung
        // Setup/uninstall forever with no exit code. Every direct
        // tool now runs through the RunBoundedTool watchdog (124
        // on timeout, exact exit code otherwise); the only raw
        // wait left is the user-visible elevated VSTO installer.
        check(Has(iss, "function RunBoundedTool(") &&
              Has(iss, "WaitForExit(' + IntToStr(TimeoutMs)") &&
              Has(iss, "TOOL_TIMEOUT") &&
              Has(iss, "exit 124"),
            "ui0137d25: bounded-tool watchdog with 124 timeout");
        check(Has(iss, "WaitForExit(1200000)") &&
              Has(iss, "'-ExecutionPolicy RemoteSigned ' + Params"),
            "ui0137d25: helpers keep their 1200s bound via watchdog");
        check(!Has(iss, "Exec(ExpandConstant('{cmd}')") &&
              !Has(iss, "Exec(ExpandConstant('{sys}') + '\\schtasks.exe'") &&
              !Has(iss, "Exec(ExpandConstant('{sys}') + '\\certutil.exe'") &&
              !Has(iss, "Exec(ExpandConstant('{sys}') + '\\attrib.exe'"),
            "ui0137d25: no raw unbounded Exec for system tools");
        // ui0237: rotated/pending cert removal moved to the
        // identity-checked helper; only the missing-helper
        // current-marker fallback still calls certutil (x2).
        check(Count(iss, "RunBoundedTool(ExpandConstant('{sys}') + '\\certutil.exe'") == 4 &&
              Count(iss, "60000, ResultCode) then") >= 3,
            "ui0137d25: remaining certutil calls bounded at 60s");
        check(Has(iss, "120000, ResultCode) then") &&
              Has(iss, "30000, ResultCode);"),
            "ui0137d25: signature check 120s, attrib 30s bounds");
        check(Count(iss, "ewWaitUntilTerminated") == 4,
            "ui0137d25: only watchdog + elevated VSTO wait raw");

        // --- SetBusy focus capture ordering: capture ran after
        // Model/Attach were disabled and ClearExecutionStatus had
        // collapsed the status row/activity box, so the re-home
        // read dead elements and never fired; activity-history,
        // Review Refresh and inline-confirm focus were uncaptured.
        int setBusy = chat.IndexOf("public void SetBusy(bool busy)",
            StringComparison.Ordinal);
        int capture = chat.IndexOf("bool statusFocused =",
            StringComparison.Ordinal);
        int clear = chat.IndexOf("ClearExecutionStatus();",
            StringComparison.Ordinal);
        check(setBusy >= 0 && capture > setBusy && capture < clear,
            "ui0137d25: SetBusy captures focus before collapse");
        check(Has(chat, "ExecutionHistory.IsKeyboardFocusWithin") &&
              Has(chat, "ReviewRefreshButton.IsKeyboardFocused") &&
              Has(chat, "InlineConfirmBorder.IsKeyboardFocusWithin"),
            "ui0137d25: activity/refresh/confirm focus captured");

        // --- Self-collapsing controls dropped keyboard focus:
        // status close + its 4s timer, pending-image remove,
        // show-earlier last page, jump-to-bottom glide end.
        check(Count(chat, "StatusBorder.IsKeyboardFocusWithin") == 2 &&
              Has(chat, "PendingImageBorder.IsKeyboardFocusWithin") &&
              Has(chat, "ShowEarlierButton.IsKeyboardFocused") &&
              Has(chat, "JumpToBottomButton.IsKeyboardFocused"),
            "ui0137d25: self-collapsing controls re-home focus");

        // --- Review panel: close/toggle collapse and the row
        // rebuild (Children.Clear) destroyed the focused control.
        check(Count(chat, "ReviewBorder.IsKeyboardFocusWithin") == 2 &&
              Has(chat, "ReviewPanel.IsKeyboardFocusWithin"),
            "ui0137d25: review close/rebuild re-home focus");

        check(CountKeys(en) == 428 && CountKeys(fa) == 428,
            "ui0137d25: fa/en key parity 428=428");
    }
}
