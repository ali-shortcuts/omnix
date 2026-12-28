using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer/localization bug hunt 2026-12-24 05:07 Kabul
// (base e781e4d): pure-logic checks plus source-contract checks for
// the WPF/installer surfaces the Linux harness cannot compile or run.
internal static class BughuntUi0507Tests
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
        check(root != null, "ui0507: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string workspace = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string workspaceXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string about = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string controller = Read(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string verify = Read(root, "build/post-install-verify.ps1");
        string maintenance = Read(root,
            "build/office-registration-maintenance.ps1");
        string docsGate = Read(root, "build/check-docs-counts.py");
        string locGate = Read(root, "build/check-localization.py");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");

        // --- Composer cap decision + reference search perf ---
        check(Has(chatXaml, "MaxLength=\"65536\"") &&
              Has(chat, "AddPastingHandler(InputBox") &&
              Has(chat, "S.Chat.MessageTooLong"),
            "ui0507: composer capped at send cap, over-cap paste warns");
        check(Has(workspaceXaml, "MaxLength=\"200\"") &&
              Has(workspace, "_referenceDebounce") &&
              Has(workspace, "FromMilliseconds(250)"),
            "ui0507: learn search debounced and query capped");

        // --- Selected model stays visible / selection survives ---
        check(Has(workspace, "ChatPage.RefreshModeSpeedBoxes()") &&
              Has(controller, "e.HasField(\"Models\")"),
            "ui0507: model button syncs on chat entry and settings change");
        check(Has(settings, "RefreshModelOptions(EffectiveModelId)") &&
              !Has(settings, "RefreshModelOptions(selected)"),
            "ui0507: detect/test completion keeps mid-run selection");
        check(Has(settings, "catch (OmnixException ex)") &&
              Has(settings, "ErrorPresenter.Format(ex)"),
            "ui0507: detect shows localized validation detail");

        // --- Language switch / theme / about races ---
        check(Has(settings, "TestResultText.Text = \"\";") &&
              Has(about, "DiagnosticsStatus.Text = \"\";") &&
              Has(chat, "SetStatus(\"\");"),
            "ui0507: transient status cleared on language switch");
        check(Has(chat, "IsHighContrastEffective") &&
              Has(about, "_learningStatusGeneration"),
            "ui0507: HC toggle no stored flip, about load generation guard");
        check(Has(bubble, "text.Replace(\"_\", \"__\")"),
            "ui0507: citation chip underscore is data not access key");

        // --- Image decode bounds ---
        check(Has(chat, "bmp.DecodePixelWidth = 112") &&
              Has(chat, "bitmap.DecodePixelWidth = 640") &&
              Has(chat, "PendingImage.Source = null;") &&
              Has(bubble, "image.DecodePixelWidth") &&
              Has(bubble, "image.DecodePixelHeight"),
            "ui0507: thumbnails decode bounded, pending source released");

        // --- Direction scripts / tatweel (pure logic) ---
        check(TextDirection.IsRtl("ދިވެހި", false) &&
              TextDirection.IsRtl("ܫܠܡܐ", false) &&
              !TextDirection.IsRtl("สวัสดี", true) &&
              !TextDirection.IsRtl("বাংলা", true),
            "ui0507: Thaana/Syriac RTL, Thai/Bengali LTR direction");
        check(TextDirection.FirstStrongIsRtl("ـabc") == false,
            "ui0507: tatweel alone is not a strong RTL letter");

        // --- Bidi isolate particles (pure logic) ---
        string minus = BidiText.IsolateLtr("دما −5 درجه");
        check(minus.IndexOf("−5") >= 0 &&
              minus.IndexOf('\u2066') < minus.IndexOf('−'),
            "ui0507: U+2212 minus inside the LTR isolate");
        string percent = BidiText.IsolateLtr("50٪");
        check(percent.IndexOf("50٪") >= 0 &&
              percent.IndexOf('\u2069') > percent.IndexOf('٪'),
            "ui0507: Arabic percent inside the LTR isolate");
        string quoted = BidiText.IsolateLtr("Sheet 'My Sheet'!A1");
        check(quoted.IndexOf("'My Sheet'!A1") >= 0,
            "ui0507: quoted sheet name isolated as one run");

        // --- Count grouping + plural neutrality ---
        check(BidiText.FormatCount(1000, false) == "1,000" &&
              BidiText.FormatCount(65536, true) == "۶۵٬۵۳۶" &&
              BidiText.FormatCount(999, true) == "۹۹۹" &&
              BidiText.FormatCount(-1234567, false) == "-1,234,567",
            "ui0507: FormatCount groups en/fa counts");
        check(Has(en, "…and {0} more not listed.") &&
              !Has(en, "more chats not listed") &&
              !Has(en, "more models not listed") &&
              Has(locGate, "more\\s+"),
            "ui0507: plural-neutral more-count strings, gate covers evasion");

        // --- Installer: verify honesty ---
        // Union with v0.2 final: -HostNames/-ExpectedVersion is the
        // stronger form of this cycle's -ExpectedHosts.
        check(Has(verify, "[string]$HostNames") &&
              Has(verify, "expected host has no canonical") &&
              Has(iss, "-HostNames"),
            "ui0507: verify fails when an expected host lost registration");
        check(Has(verify, "Get-Process -Name $processName") &&
              Has(verify, "$addinProgId -eq 'OMNIX'") &&
              !Has(verify, "-like '*OMNIX*'"),
            "ui0507: COM verify never hijacks running Office, exact ProgId");
        check(Has(verify, "GetValueKind('LoadBehavior')") &&
              Has(maintenance, "GetValueKind('LoadBehavior')"),
            "ui0507: registry value kinds checked in verify+maintenance");

        // --- Installer: consent / task / redaction / sweep ---
        check(Has(iss, "HasSetupParam('OMNIXALLOWVSTODOWNLOAD') or") &&
              Has(iss, "HasSetupParam('ALLOWVSTODOWNLOAD')") &&
              Has(iss, "HasSetupParam('ALLOWVSTOINSTALL')"),
            "ui0507: silent Lite needs download AND install consent");
        // Union with v0.2 final: task installed unconditionally
        // (stronger than registration-correct-only).
        check(Has(iss, "maintenance task is installed unconditionally") &&
              Has(iss, "MaintenanceTaskInstalled := InstallMaintenanceTask();"),
            "ui0507: maintenance task installed when registration correct");
        // Union with v0.2 final: RedactProfilePaths/RedactOnePath is
        // the stronger form of this cycle's RedactPathForms.
        check(Has(iss, "function RedactProfilePaths") &&
              Has(iss, "procedure RedactOnePath") &&
              Has(verify, "EscapeUriString") &&
              Has(verify, "Add-Content -LiteralPath"),
            "ui0507: URI-form profile redaction, literal log paths");
        check(Has(iss, "function DeleteFileClearReadOnly") &&
              Has(iss, "attrib.exe") &&
              Has(iss, "Swept root is a FILE"),
            "ui0507: no-follow sweep clears read-only, handles root file");

        // --- Helpers: rooted paths are literal ---
        string task = Read(root, "build/install-maintenance-task.ps1");
        string trust = Read(root, "build/install-vsto-trust.ps1");
        string cert = Read(root, "build/remove-dev-cert.ps1");
        string classify = Read(root, "build/classify-dev-cert.ps1");
        check(Has(maintenance, "IsPathRooted($trimmed)") &&
              Has(task, "IsPathRooted($trimmed)") &&
              Has(trust, "IsPathRooted($InstallDir)") &&
              Has(cert, "IsPathRooted($InstallDir)"),
            "ui0507: rooted InstallDir literal, %VAR% segment preserved");
        check(Has(trust, "Set-Content -LiteralPath") &&
              Has(classify, "[IO.Directory]::CreateDirectory($dir)"),
            "ui0507: bracket paths safe in staged helpers");

        // --- Docs gate blind spots ---
        check(Has(docsGate, "Automated tests \\|") &&
              Has(docsGate, "ENGINEERING-PLAYBOOK") &&
              Has(docsGate, "capabilities \\|") &&
              !Has(Read(root, "docs/ENGINEERING-PLAYBOOK.md"),
                  "Main commit"),
            "ui0507: docs gate covers table/fa claims, stale row gone");
    }
}
