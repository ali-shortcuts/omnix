using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer/localization bug hunt 2026-12-24 06:07 Kabul
// (base b0aea1c ui0507): pure-logic checks plus source-contract
// checks for the WPF/installer surfaces the Linux harness cannot
// compile or run.
internal static class BughuntUi0607Tests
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
        check(root != null, "ui0607: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string verify = Read(root, "build/post-install-verify.ps1");
        string maintenance = Read(root,
            "build/office-registration-maintenance.ps1");
        string task = Read(root, "build/install-maintenance-task.ps1");

        // --- UNC-root quoted {app} swallowed the next switch ---
        check(Has(iss, "function AppDirForCommandLine(Param: String)") &&
              !Has(iss, "'\" -InstallDir \"' + ExpandConstant('{app}')") &&
              Has(iss, "{code:AppDirForCommandLine}"),
            "ui0607: quoted InstallDir never ends in backslash-quote");
        check(Has(task, "$quotedInstallDir = $InstallDir.TrimEnd('\\')") &&
              Has(task, "'^[A-Za-z]:$'"),
            "ui0607: task action InstallDir quoting root-safe");

        // --- Maintenance -Remove false success / stale evidence ---
        check(Has(maintenance,
                  "$remaining = Get-OwnedRegistrationKeyCount") &&
              !Has(maintenance, "CorrectAfter=$null; Pass=$true") &&
              Has(maintenance, "$report.OverallPass = $false"),
            "ui0607: -Remove read-back pass, report-write failure fails");
        check(Has(task, "$report.Pass = $false") &&
              Has(task, "report write failed"),
            "ui0607: task report-write failure fails the run");

        // --- COM verify TOCTOU: user-opened Office read-only ---
        int userControl = verify.IndexOf("$app.UserControl",
            StringComparison.Ordinal);
        int hide = verify.IndexOf("$app.Visible = $false",
            StringComparison.Ordinal);
        check(userControl >= 0 && hide > userControl &&
              Has(verify, "$preExisting = $true"),
            "ui0607: UserControl checked before hiding Office");

        // --- BOM-less ps1 must be pure ASCII (PS 5.1) ---
        bool ascii = true;
        foreach (char c in task) if (c > 127) ascii = false;
        check(ascii, "ui0607: install-maintenance-task.ps1 pure ASCII");

        // --- Direction scripts (pure logic) ---
        check(!TextDirection.IsRtl("Tiếng Việt", true) &&
              !TextDirection.IsRtl("සිංහල", true) &&
              !TextDirection.IsRtl("ພາສາລາວ", true) &&
              !TextDirection.IsRtl("བོད་སྐད", true),
            "ui0607: Vietnamese/Sinhala/Lao/Tibetan LTR direction");

        // --- Bidi isolate particles (pure logic) ---
        string viet = BidiText.IsolateLtr("مدل Tiếng Việt خوب");
        check(viet.IndexOf("Tiếng Việt") >= 0 &&
              viet.IndexOf('\u2066') < viet.IndexOf("Tiếng") &&
              viet.IndexOf('\u2069') > viet.IndexOf("Việt"),
            "ui0607: Vietnamese run isolated as one LTR run");
        string bracket = BidiText.IsolateLtr("مدل GPT]");
        check(bracket.IndexOf("GPT\u2069]") >= 0,
            "ui0607: unmatched trailing ] stays outside isolate");
        string brace = BidiText.IsolateLtr("مدل GPT})");
        check(brace.IndexOf("GPT\u2069})") >= 0,
            "ui0607: unmatched trailing }) stay outside, in order");
        string balanced = BidiText.IsolateLtr("مدل [GPT]");
        check(balanced.IndexOf("[GPT]") >= 0 &&
              balanced.IndexOf('\u2069') > balanced.IndexOf("[GPT]"),
            "ui0607: balanced brackets stay inside isolate");
    }
}
