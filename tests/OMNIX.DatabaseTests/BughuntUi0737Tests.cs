using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer/localization bug hunt 2026-12-24 07:37 Kabul
// (base db585e2 ui0707): source-contract checks for the WPF /
// installer / PowerShell surfaces the Linux harness cannot run,
// starting from the ui0707 backlog.
internal static class BughuntUi0737Tests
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

    private static string Slice(string text, string start, string end)
    {
        int a = text.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return string.Empty;
        int b = text.IndexOf(end, a + start.Length,
            StringComparison.Ordinal);
        return b < 0 ? text.Substring(a) : text.Substring(a, b - a);
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0737: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string trust = Read(root, "build/install-vsto-trust.ps1");
        string task = Read(root, "build/install-maintenance-task.ps1");
        string diagnose = Read(root, "tools/OMNIX-Diagnose.bat");
        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string chatXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string workspace = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string dialogs = Read(root,
            "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");

        // --- Backlog: destructive unreadable registry value ---
        // The empty-WOW-OMNIX branch read RegQueryStringValue
        // failure (value exists as REG_BINARY/DWORD, or ACL) as
        // "empty" and deleted a key never proven ours.
        string owned = Slice(iss,
            "function IsOwnedDuplicateAddinKey",
            "procedure RemoveDuplicateAddinKeysInRoot");
        check(Has(owned, "not RegValueExists(HKCU, Key, 'Manifest')") &&
              Has(owned, "not RegValueExists(HKCU, Key, 'FriendlyName')") &&
              Has(owned, "not RegValueExists(HKCU, Key, 'Description')"),
            "ui0737: empty WOW key delete requires values truly absent");

        // --- Backlog: VSTOInstaller Authenticode / fallback ---
        // Path shape alone let an env-redirected CommonProgramFiles
        // plant "...\Microsoft Shared\VSTO\10.0\VSTOInstaller.exe"
        // in a user-writable folder and have it executed.
        string identity = Slice(trust,
            "function Test-VstoInstallerIdentity", "\ntry {");
        check(Has(identity, "Get-AuthenticodeSignature") &&
              Has(identity, "O=Microsoft Corporation") &&
              Has(identity, "$signature.Status -eq 'Valid'") &&
              // Round 15: Status alone rejected the real tool at the
              // canonical path (exists=True identity=False); a
              // non-Valid status now needs a signer chain building
              // to a Microsoft root, and the probe names sigStatus.
              Has(identity, "Microsoft Root Certificate Authority") &&
              // Round 16: NoCheck revocation still failed Build()
              // without the Ignore*RevocationUnknown flags, and the
              // probe must name chain status/root/product.
              Has(identity, "IgnoreEndRevocationUnknown") &&
              Has(identity, "IgnoreRootRevocationUnknown") &&
              Has(trust, "chainStatus=") &&
              Has(trust, "sigStatus="),
            "ui0737: VSTOInstaller must be Microsoft-signed, not just shaped");

        // --- Backlog: IsProcessRunning fail-open ---
        // The pipe exit code is find's: tasklist failing produced
        // empty stdout, find exit 1, "not running", and Setup ran
        // under a live Office.
        string probe = Slice(iss, "function IsProcessRunning",
            "{ --- Compatibility gate");
        // Round-9/10: the INFO no-match line exempts only the
        // exit code; a real error line still fails closed even
        // beside INFO (probe cut short is unknown, never absent).
        check(Has(probe, "ProbeFound or ProbeSawError or") &&
              Has(probe, "((ResultCode <> 0) and not ProbeNoMatch)") &&
              Has(iss, "NO TASKS ARE RUNNING") &&
              Has(probe, "tasklist.exe") &&
              !Has(probe, "find.exe"),
            "ui0737: tasklist failure fails closed (direct probe union)");

        // --- Backlog: unbounded helper wait ---
        // ewWaitUntilTerminated alone hung Setup forever on a
        // wedged helper (COM modal, ScheduledTasks service).
        string helper = Slice(iss, "function RunSetupPowerShell",
            "function B2S");
        check(Has(helper, "WaitForExit(1200000)") &&
              Has(helper, "HELPER_TIMEOUT") &&
              Has(helper, "exit 124") &&
              Has(helper, "exit $p.ExitCode"),
            "ui0737: setup helper wait bounded, exit code propagated");

        // --- Backlog: maintenance task verify ---
        // Read-back accepted any RunLevel except Highest (empty
        // included) and never checked the action executable.
        check(Has(task, "RunLevel -eq 'Limited'") &&
              Has(task, "$executeOk") &&
              Has(task, "$limited -and $executeOk"),
            "ui0737: maintenance task verify exact Limited + powershell exe");

        // --- Backlog: installer.iss BOM ---
        // Sole non-ASCII script without a BOM: pre-6.3 Inno reads
        // it as ANSI and the Persian custom messages mojibake.
        byte[] issBytes = File.ReadAllBytes(
            Path.Combine(root, "installer", "installer.iss"));
        check(issBytes.Length > 3 && issBytes[0] == 0xEF &&
              issBytes[1] == 0xBB && issBytes[2] == 0xBF,
            "ui0737: installer.iss carries UTF-8 BOM like every sibling");

        // --- Backlog: evidence readers encoding ---
        // Diagnose read UTF-8-no-BOM logs with PS 5.1 Get-Content
        // (ANSI default): Persian journey/event lines mojibake.
        check(Has(diagnose, "runtime-journey.log -Tail 200 -Encoding UTF8") &&
              Has(diagnose, "runtime-events.jsonl -Tail 80 -Encoding UTF8"),
            "ui0737: Diagnose reads evidence logs as UTF8");

        // --- Backlog: pane Ctrl+C focus + hidden selection ---
        // Handler lived on ChatView only: focus on the top row or
        // Settings page (siblings) made Ctrl+C stop dead, with no
        // Stop button fallback. Hidden stale selections also won
        // copy over stop forever.
        check(Has(workspace, "ChatPage.HandlePaneCtrlC(sender, e)") &&
              Has(chat, "internal void HandlePaneCtrlC"),
            "ui0737: Ctrl+C stop wired at pane root, not ChatView only");
        string selected = Slice(chat, "private string SelectedCopyText",
            "private void OnSelectionKeyDown");
        check(Has(selected, "ConversationBox.IsVisible") &&
              Has(selected, "ExecutionHistory.IsVisible") &&
              Has(selected, "InlineConfirmDetails.IsVisible") &&
              Has(selected, "MessagesScroll.IsVisible"),
            "ui0737: hidden stale selections cannot hijack Ctrl+C stop");

        // --- Backlog: fa/en switch mid-request activity ---
        // Dedupe key carried localized content: after a switch the
        // same step appended a duplicate line, timer reset.
        check(Has(chat, "\"waiting-header\"") &&
              Has(chat, "rawOperation.Replace") &&
              !Has(chat, "string historyKey = (phase ?? \"\") + \"|\" + content;"),
            "ui0737: activity dedupe key is language-independent");

        // --- Backlog: menu overflow on short pane ---
        // ChatView menus kept the 160 floor WorkspaceView proved
        // wrong; submenu was hard-capped 380 regardless of pane.
        check(!Has(chat, "Math.Max(160, Math.Min(380") &&
              Has(chat, "Math.Max(80, Math.Min(380, ActualHeight - 48))") &&
              Has(chat, "OnSubmenuOpenedCap") && !Has(chatXaml, "AncestorType={x:Type ContextMenu}"),
            "ui0737: menu floor 80 everywhere, submenu capped to menu");

        // --- Backlog: modal theme/HC refresh ---
        // Dialog brushes were build-time snapshots; an HC/day-night
        // flip while a confirmation was open left it in the old
        // palette while the pane flipped.
        check(Has(dialogs, "ThemeChanged += onThemeChanged") &&
              Has(dialogs, "ThemeChanged -= onThemeChanged") &&
              Has(dialogs, "_themeRefreshers") &&
              Has(dialogs, "ApplyPreviewTheme(previewBox)") &&
              Has(dialogs, "ApplyPreviewTheme(after)"),
            "ui0737: modal dialogs follow theme/HC flips while open");

        // --- Fresh: streaming answer duplicated mid-stream ---
        // Tab switch / theme flip re-rendered the partial answer
        // as markdown and nulled _streamingRun; the next chunk
        // appended a fresh whole-text run after that copy.
        string streaming = Slice(bubble,
            "public void AppendStreamingText",
            "public void ReplaceText");
        check(Has(streaming, "_doc.Blocks.Clear()") &&
              streaming.IndexOf("_doc.Blocks.Clear()",
                  StringComparison.Ordinal) <
              streaming.IndexOf("_streamingRun = new Run()",
                  StringComparison.Ordinal),
            "ui0737: streaming preview replaces doc, never duplicates");

        // --- Fresh: direction scan remainder ---
        // IsRtl rescanned the full text through the 20k-capped
        // FirstStrongIsRtl, so a first strong letter past 20k
        // neutrals was never reached (compactchat failure).
        check(!TextDirection.IsRtl(
                new string('@', 20000) + " hello", true),
            "ui0737: first strong past 20k neutrals decides direction");

        // --- Hunter: lifecycle acceptance canonical key ---
        // It enumerated only legacy 16.0/15.0 keys: healthy
        // installs failed Baseline, surviving canonical key
        // passed AfterUninstall vacuously.
        string lifecycle = Read(root,
            "tools/lifecycle-core-acceptance.ps1");
        check(Has(lifecycle, "Office\\$officeHostName\\Addins\\OMNIX") &&
              Has(lifecycle, "canonical registration missing") &&
              Has(lifecycle, "legacy/duplicate registration present"),
            "ui0737: lifecycle proof checks canonical, forbids legacy");

        // --- Hunter: unreadable values, destructive/false-clean ---
        string removeOwned = Slice(iss,
            "procedure RemoveOwnedRegistration",
            "procedure RemoveAddinRegistry");
        check(Has(removeOwned,
                "not RegValueExists(HKCU, Key, 'Manifest')"),
            "ui0737: pair-only delete requires Manifest truly absent");
        string inclusion = Slice(iss,
            "function VstoInclusionEntries",
            "procedure VerifyUninstallComplete");
        check(Has(inclusion, "RegValueExists(HKCU, Key, 'Url')") &&
              Has(inclusion, "Result := Result + 1"),
            "ui0737: unreadable inclusion Url is residue, not zero");
        string maintenance = Read(root,
            "build/office-registration-maintenance.ps1");
        string regValues = Slice(maintenance,
            "function Get-RegistrationValues",
            "function Test-OwnedRegistrationKey");
        check(!Has(regValues,
                "Get-ItemProperty -LiteralPath $Path -ErrorAction SilentlyContinue") &&
              Has(regValues,
                "Get-ItemProperty -LiteralPath $Path -ErrorAction Stop"),
            "ui0737: maintenance registry read error surfaces");
        string verify = Read(root, "build/post-install-verify.ps1");
        check(Has(verify, "UNREADABLE") &&
              Has(verify, "values could not be read"),
            "ui0737: verify unreadable duplicate is a shape problem");

        // --- Hunter: maintenance repair steals foreign key ---
        check(Has(maintenance,
                "refusing to overwrite it") &&
              Has(maintenance, "Test-OwnedRegistrationKey $canonicalPath"),
            "ui0737: repair refuses foreign canonical registration");

        // --- Hunter: kill without wait / command policy ---
        // No external kill tool (policy blocks taskkill.exe on
        // locked-down machines): descendants die first via CIM,
        // root is killed, and the tree is waited on.
        check(Has(trust, "Stop-OmnixTree") &&
              Has(trust, "Get-CimInstance Win32_Process") &&
              Has(trust, "WaitForExit(10000)") &&
              !Has(trust, "taskkill") &&
              !Has(iss, "taskkill"),
            "ui0737: descendant kill without taskkill, tree waited");

        // --- Hunter: maintenance task path/enabled/env exe ---
        check(Has(task, "-TaskPath '\\'") &&
              Has(task, "$enabledOk") &&
              Has(task, "[Environment]::SystemDirectory") &&
              !Has(task, "$exe = \"$env:SystemRoot"),
            "ui0737: task root path, enabled verify, system exe");

        // --- Hunter: junction target residue ---
        check(Has(iss, "NoteJunctionResidue") &&
              Has(iss, "target data may remain") &&
              Has(iss, "Residue := Residue + JunctionResidueText"),
            "ui0737: junction target reported as uninstall residue");

        // --- Hunter: package payload delete safety ---
        string package = Read(root, "build/package.ps1");
        check(Has(package, "Remove-TreeNoFollow $payload") && !Has(package, "Remove-Item -LiteralPath $payload -Recurse") &&
              Has(package, "FileAttributes]::ReparsePoint") &&
              !Has(package, "Remove-Item -Recurse -Force $payload"),
            "ui0737: payload delete literal-path and junction-safe");

        // --- Backlog: streaming render O(n^2) ---
        // Whole-paragraph relayout every 150ms flush on a long
        // answer; past 32k repaint only every 4k new chars.
        check(Has(streaming, "_streamingPaintedLength") &&
              Has(streaming, "_rawText.Length - _streamingPaintedLength < 4096"),
            "ui0737: long-stream paint throttled, final render complete");
    }
}
