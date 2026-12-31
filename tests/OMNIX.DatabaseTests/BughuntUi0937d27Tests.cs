// Lane UI/installer bug hunt 2026-12-27
// 09:37 Kabul (base 84dd311 ui0907d27):
//  1. Secret shapes: collector gated
//     PostHog phx_, Grafana glsa_, Render
//     rnd_, Netlify nfp_, Square sq0atp-
//     and Heroku HRKU- but SettingsInput
//     recorded them verbatim. Length-
//     gated parity; public phc_ and short
//     slugs pass, corpus 0 FP.
//  2. Env gate other scripts: office-
//     registration known-Office paths
//     trusted relative/root-relative env
//     ProgramFiles (planted EXCEL.EXE in
//     the logon cwd counted as installed
//     Office); ensure-vsto-sdk and build-
//     with-fallbacks executed vswhere/
//     setup.exe from a relative env
//     ProgramFiles(x86). Fully-qualified
//     (drive/UNC) only, else skip/fail.
//  3. Fallback-log remaining paths: the
//     deployment-detail read and the
//     failure bug-file message still
//     named localappdata OMNIX logs even
//     when InstallerLogDir/helpers fell
//     back to app logs, so the diagnostic
//     was missed and support was sent to
//     a file that does not exist there.
//  4. Pane RTL hunt: Old Persian and
//     Egyptian Hieroglyphs Extended
//     (astral LTR gaps), astral squared/
//     circled Latin (So, no letter vote)
//     and BMP circled katakana had no
//     strong-LTR vote, so such an answer
//     fell back to the fa UI direction.
//  5. UI exact-rule pins (Ali): top row
//     Chat|Templates|Settings|menu only,
//     no OMNIX label, black chat bg,
//     day/night parity, Waiting for
//     model only, Ctrl+C no Stop button,
//     no switch dialog, masked key+eye,
//     fa/en 410 placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

internal static class BughuntUi0937d27Tests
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

    private static string Read(string root, params string[] parts)
    {
        var all = new List<string> { root };
        all.AddRange(parts);
        return File.ReadAllText(Path.Combine(all.ToArray()));
    }

    private static Dictionary<string, string> Strings(string xml)
    {
        var map = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(xml,
            "x:Key=\"([^\"]+)\"[^>]*>([^<]*)<"))
            map[m.Groups[1].Value] = m.Groups[2].Value;
        return map;
    }

    private static string Placeholders(string value)
    {
        var seen = new List<string>();
        foreach (Match m in Regex.Matches(value, "\\{(\\d+)"))
            if (!seen.Contains(m.Groups[1].Value))
                seen.Add(m.Groups[1].Value);
        seen.Sort();
        return string.Join(",", seen.ToArray());
    }

    private static HashSet<string> Keys(string xaml)
    {
        var set = new HashSet<string>();
        foreach (Match m in Regex.Matches(xaml,
            "x:Key=\"([^\"]+)\""))
            set.Add(m.Groups[1].Value);
        return set;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0937d27: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string settingsInput = Read(root, "src",
            "OMNIX.Core", "Ui", "SettingsInput.cs");
        string maintScan = Read(root, "build",
            "office-registration-maintenance.ps1");
        string ensureSdk = Read(root, "build",
            "ensure-vsto-sdk.ps1");
        string buildFallbacks = Read(root, "build",
            "build-with-fallbacks.ps1");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string workspace = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "WorkspaceView.xaml");
        string dark = Read(root, "src", "OMNIX.Core",
            "Theming", "Themes", "Dark.xaml");
        string light = Read(root, "src", "OMNIX.Core",
            "Theming", "Themes", "Light.xaml");
        string chatView = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "ChatView.xaml.cs");
        string chatXaml = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "ChatView.xaml");
        string settings = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "SettingsView.xaml");

        // 1. phx_/glsa_/rnd_/nfp_/sq0atp-/HRKU-
        // SettingsInput length-gated parity
        // with the collector; public/short pass.
        string body = "aB3dE6gH9jK2mN5pQ8sT1vW4yZ7cF";
        check(ingest.Contains("phx_") &&
              ingest.Contains("glsa_") &&
              settingsInput.Contains("\"phx_\"") &&
              settingsInput.Contains("\"glsa_\"") &&
              settingsInput.Contains("\"rnd_\"") &&
              settingsInput.Contains("\"nfp_\"") &&
              settingsInput.Contains("\"sq0atp-\"") &&
              settingsInput.Contains("\"hrku-\"") &&
              SettingsInput.SafeMonitorToken(
                  "phx_" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "glsa_" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "rnd_" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "nfp_" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "sq0atp-" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "HRKU-" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "phc_" + body) == "phc_" + body &&
              SettingsInput.SafeMonitorToken(
                  "phx_guide") == "phx_guide" &&
              SettingsInput.SafeMonitorToken(
                  "rnd_guide") == "rnd_guide" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini",
            "ui0937d27: phx/glsa/rnd/nfp/sq0atp/hrku, slugs pass");

        // 2. Env gate: known-Office ProgramFiles
        // and vswhere/setup ProgramFiles(x86)
        // fully qualified only.
        check(maintScan.Contains("ui0937d27") &&
              maintScan.Contains(
                  "$root -notmatch '^[A-Za-z]:[\\\\/]|^\\\\\\\\'") &&
              ensureSdk.Contains("ui0937d27") &&
              ensureSdk.Contains(
                  "${env:ProgramFiles(x86)} -notmatch") &&
              buildFallbacks.Contains("ui0937d27") &&
              buildFallbacks.Contains(
                  "${env:ProgramFiles(x86)} -notmatch"),
            "ui0937d27: ProgramFiles env fully qualified");

        // 3. Fallback-log remaining paths:
        // deployment detail + bug-file message
        // follow InstallerLogDir/app logs.
        check(iss.Contains("ui0937d27") &&
              iss.Contains(
                  "InstallerLogDir() + '\\vsto-deployment.log'") &&
              iss.Contains(
                  "ExpandConstant('{app}') + '\\logs\\vsto-deployment.log'") &&
              iss.Contains(
                  "InstallerLogDir() + '\\omnix-bugs.json'") &&
              !iss.Contains(
                  "ExpandConstant('{localappdata}') + '\\OMNIX\\logs\\vsto-deployment.log'") &&
              !iss.Contains(
                  "ExpandConstant('{localappdata}') + '\\OMNIX\\logs\\omnix-bugs.json'") &&
              iss.Contains("Fallback helper-log segment"),
            "ui0937d27: fallback log read/message follow log dir");

        // 4. RTL hunt: astral LTR gaps and
        // enclosed Latin/katakana vote LTR
        // even in a fa UI; RTL/fa/en kept.
        check(!TextDirection.IsRtl(
                  "\U000103A0\U000103A1", true) &&
              !TextDirection.IsRtl(
                  "\U00013460\U00013461", true) &&
              !TextDirection.IsRtl(
                  "\U0001F130\U0001F131", true) &&
              !TextDirection.IsRtl(
                  "\U0001F150\U0001F151", true) &&
              TextDirection.IsStrongLtr('\u32D0') &&
              TextDirection.IsRtl(
                  "\U0001E900\U0001E901", false) &&
              TextDirection.IsRtl("سلام دنیا", false) &&
              !TextDirection.IsRtl("hello world", true) &&
              TextDirection.IsRtl("۱۲۳", true) &&
              !TextDirection.IsRtl("123", false),
            "ui0937d27: astral/enclosed LTR vote, RTL kept");

        // 5. UI exact-rule pins + fa/en parity.
        int iChat = workspace.IndexOf("x:Name=\"TabChat\"",
            StringComparison.Ordinal);
        int iTemplates = workspace.IndexOf(
            "x:Name=\"TemplatesButton\"", StringComparison.Ordinal);
        int iSettings = workspace.IndexOf(
            "x:Name=\"TabSettings\"", StringComparison.Ordinal);
        int iMenu = workspace.IndexOf(
            "x:Name=\"WorkspaceMenuButton\"",
            StringComparison.Ordinal);
        check(iChat >= 0 && iChat < iTemplates &&
              iTemplates < iSettings && iSettings < iMenu &&
              workspace.Contains("Content=\"\u2630\"") &&
              !workspace.Contains("Content=\"OMNIX\"") &&
              !workspace.Contains("Text=\"OMNIX\"") &&
              dark.Contains(
                  "x:Key=\"C.Background\">#000000<"),
            "ui0937d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0937d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0937d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0937d27 pin: masked API key with eye toggle");
        var en = Strings(enXml);
        var fa = Strings(faXml);
        bool parity = en.Count == 410 && fa.Count == 410;
        foreach (var kv in en)
        {
            string faValue;
            if (!fa.TryGetValue(kv.Key, out faValue) ||
                Placeholders(kv.Value) !=
                Placeholders(faValue))
                parity = false;
        }
        check(parity,
            "ui0937d27 pin: fa/en 410 keys, placeholder parity");
    }
}
