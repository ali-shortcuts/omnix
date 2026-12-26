using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer/localization bug hunt 2026-12-24 08:37 Kabul
// (base db585e2 ui0707 + finished ui0737 dirty work): behavioral
// direction/bidi checks plus source contracts for the WPF /
// installer / PowerShell surfaces the Linux harness cannot run.
internal static class BughuntUi0837Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0837: repo root found");
        if (root == null) return;

        // Supplementary-plane RTL scripts were invisible to the
        // char-based direction scan (Adlam, Hanifi Rohingya,
        // Old Hungarian, Imperial Aramaic, Phoenician).
        check(TextDirection.FirstStrongIsRtl("\U0001E900\U0001E901") == true &&
              TextDirection.FirstStrongIsRtl("\U00010D00") == true &&
              TextDirection.FirstStrongIsRtl("\U00010C80") == true &&
              TextDirection.FirstStrongIsRtl("\U00010840") == true &&
              TextDirection.FirstStrongIsRtl("\U00010900") == true,
            "ui0837: supplementary RTL scripts are strong RTL");
        check(TextDirection.IsRtl("\U0001E900\U0001E901\U0001E902", false),
            "ui0837: Adlam answer is RTL in an English UI");
        // BMP holes: U+0620 Kashmiri Yeh, presentation ligatures.
        check(TextDirection.FirstStrongIsRtl("\u0620") == true &&
              TextDirection.FirstStrongIsRtl("\uFD50") == true,
            "ui0837: BMP RTL holes U+0620/U+FD50 are strong RTL");
        // LTR holes: polytonic Greek, Tifinagh, fullwidth Latin.
        check(TextDirection.FirstStrongIsRtl("\u1F00\u1F01") == false &&
              TextDirection.FirstStrongIsRtl("\u2D30") == false &&
              TextDirection.FirstStrongIsRtl("\uFF21") == false,
            "ui0837: Greek Extended/Tifinagh/fullwidth are strong LTR");
        // Model-supplied override controls must not survive ForUi.
        string cleaned = BidiText.ForUi("abc\u202Edef", false);
        check(!cleaned.Contains("\u202E") &&
              BidiText.ForUi("\u2066Excel\u2069", true)
                  .Contains("\u2066Excel\u2069"),
            "ui0837: ForUi strips spoofing controls, adds own isolates");
        // Remainder scan without unbounded substring copy.
        string td = Read(root, "src/OMNIX.Core/Localization/TextDirection.cs");
        check(Has(td, "FirstStrongIsRtl(fullText, text.Length)") &&
              !Has(td, "fullText.Substring(text.Length)"),
            "ui0837: direction remainder scan copies nothing");

        string iss = Read(root, "installer/installer.iss");
        check(!Has(iss, "$env:SystemRoot") &&
              Has(iss, "([Environment]::SystemDirectory)") &&
              Has(iss, "WaitForExit(10000)"),
            "ui0837: helper watchdog uses SystemDirectory and waits after kill");
        check(Has(iss, "Pair-only ownership only when Manifest is truly absent"),
            "ui0837: duplicate sweep pair branch requires Manifest absent");
        check(Has(iss, "PathIsReparsePoint(S)") &&
              Has(iss, "Trailing slashes are not components"),
            "ui0837: sweep base rejects junction base and share-root slash");

        string trust = Read(root, "build/install-vsto-trust.ps1");
        check(Has(trust, "'(^|,\\s*)O=Microsoft Corporation(,|$)'"),
            "ui0837: VSTOInstaller subject anchor rejects lookalikes");
        string maint = Read(root, "build/office-registration-maintenance.ps1");
        check(Has(maint, "foreignManifest") && Has(maint, "pairContradicts"),
            "ui0837: maintenance refuses only on foreign evidence");
        check(Has(maint, "$null -eq $child.GetValue('Manifest', $null)"),
            "ui0837: HKLM pair ownership requires Manifest absent");
        string verify = Read(root, "build/post-install-verify.ps1");
        check(Has(verify, "Pair-only only when Manifest is absent/empty"),
            "ui0837: verify pair ownership requires Manifest absent");
        string task = Read(root, "build/install-maintenance-task.ps1");
        check(Has(task, "@($created.Actions).Count -eq 1") &&
              Has(task, "'Ready','Running','Queued'"),
            "ui0837: task verify exactly one action, healthy state only");
        string pkg = Read(root, "build/package.ps1");
        check(Has(pkg, "Remove-TreeNoFollow") &&
              Has(pkg, "Get-ChildItem -LiteralPath $payload"),
            "ui0837: package payload clear is link-safe and literal");
        string diag = Read(root, "tools/OMNIX-Diagnose.bat");
        check(Has(diag, "chcp 65001") && Has(diag, "UNKNOWN -- tasklist failed"),
            "ui0837: Diagnose UTF-8 console and tasklist health probe");
        string cert = Read(root, "build/remove-dev-cert.ps1");
        check(Has(cert, "Join-Path ([Environment]::SystemDirectory) 'certutil.exe'"),
            "ui0837: certutil from SystemDirectory, not env");
        string life = Read(root, "tools/lifecycle-core-acceptance.ps1");
        check(Has(life, "duplicate:") && Has(life, "QueryError") &&
              Has(life, "RunLevel -eq 'Limited'"),
            "ui0837: lifecycle sees duplicates, task query fails closed");

        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        check(Has(chat, "focusedText.IsVisible") &&
              Has(chat, "focusedRich.IsVisible"),
            "ui0837: focused hidden selection cannot win copy over Stop");
        check(Has(chat, "HandlePaneEscape") &&
              Has(Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs"),
                  "HandlePaneEscape"),
            "ui0837: inline-confirm Escape is pane-wide");
        check(Has(chat, "OnSubmenuOpenedCap") &&
              !Has(Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml"),
                  "AncestorType={x:Type ContextMenu}"),
            "ui0837: submenu cap in code, not popup-tree binding");
        check(Has(chat, "double cap = Math.Max(80, ActualHeight - 40)"),
            "ui0837: composer floor capped by pane height");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        check(Has(bubble, "_streamingPaintedUtc"),
            "ui0837: streaming throttle has a time flush");
        string dialogs = Read(root, "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        check(Has(dialogs, "w.Dispatcher.BeginInvoke(onThemeChanged)") &&
              Has(dialogs, "var refreshers = _themeRefreshers"),
            "ui0837: dialog theme refresh marshals, captures own list");

        check(Has(Read(root, "build/check-ui-contrast.py"),
                  "binds") ,
            "ui0837: contrast gate verifies B.X binds C.X");
        check(Has(Read(root, "build/check-localization.py"),
                  "bidi controls"),
            "ui0837: localization gate bans bidi controls in tables");
        check(Has(Read(root, "build/check-docs-counts.py"),
                  "automated[ \\t]+tests"),
            "ui0837: docs gate sees bold/adjective test counts");
    }
}
