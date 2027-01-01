// Lane UI/installer bug hunt 2026-12-27
// 10:07 Kabul (base b75e69e ui0937d27):
//  1. Secret shapes: collector gated
//     Tailscale tskey-, Sentry sntrys_,
//     Square sq0csp-, GitLab glagent-,
//     Axiom xapt- and Zuplo zpka_ but
//     SettingsInput recorded them
//     verbatim. Length-gated parity;
//     short slugs pass, corpus 0 FP.
//  2. Env gate acceptance scripts:
//     runtime-policy/setup-powershell
//     executed ISCC.exe from a relative
//     env ProgramFiles(x86), workspace-
//     startup executed csc.exe from a
//     relative env WINDIR, and install-
//     vsto-trust took VSTOInstaller from
//     relative CommonProgramFiles env
//     folders / a root-relative registry
//     InstallerPath. Fully-qualified
//     (drive/UNC) only, else fail/skip.
//  3. Fallback-log remaining path: the
//     bugFile field inside the created
//     omnix-bugs.json still named
//     %LOCALAPPDATA% even when the file
//     itself was created in the app-logs
//     fallback, sending support to a
//     file that does not exist there.
//  4. Pane RTL hunt: astral parenthes-
//     ized/negative-squared/squared-word
//     Latin and BMP parenthesized/
//     circled/squared CJK (So, no letter
//     vote) had no strong-LTR vote, and
//     the IsRtl majority loop never
//     counted astral enclosed Latin at
//     all (2 squared + 1 Persian = RTL).
//  5. UI exact-rule pins (Ali): top row
//     Chat|Templates|Settings|menu only,
//     no OMNIX label, black chat bg,
//     day/night parity, Waiting for
//     model only, Ctrl+C no Stop button,
//     no switch dialog, masked key+eye,
//     fa/en 412 placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

internal static class BughuntUi1007d27Tests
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
        check(root != null, "ui1007d27: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string settingsInput = Read(root, "src",
            "OMNIX.Core", "Ui", "SettingsInput.cs");
        string runtimePolicy = Read(root, "build",
            "runtime-policy-acceptance.ps1");
        string setupPs = Read(root, "build",
            "setup-powershell-acceptance.ps1");
        string workspaceStartup = Read(root, "build",
            "workspace-startup-acceptance.ps1");
        string vstoTrust = Read(root, "build",
            "install-vsto-trust.ps1");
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

        // 1. tskey-/sntrys_/sq0csp-/glagent-/
        // xapt-/zpka_ SettingsInput length-
        // gated parity; short slugs pass.
        string body = "aB3dE6gH9jK2mN5pQ8sT1vW4yZ7cF";
        check(ingest.Contains("tskey-") &&
              ingest.Contains("sntrys_") &&
              settingsInput.Contains("\"tskey-\"") &&
              settingsInput.Contains("\"sntrys_\"") &&
              settingsInput.Contains("\"sq0csp-\"") &&
              settingsInput.Contains("\"glagent-\"") &&
              settingsInput.Contains("\"xapt-\"") &&
              settingsInput.Contains("\"zpka_\"") &&
              SettingsInput.SafeMonitorToken(
                  "tskey-api-" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "sntrys_" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "sq0csp-" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "glagent-" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "xapt-" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "zpka_" + body) == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "tskey_guide") == "tskey_guide" &&
              SettingsInput.SafeMonitorToken(
                  "xapt_guide") == "xapt_guide" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini",
            "ui1007d27: tskey/sntrys/sq0csp/glagent/xapt/zpka, slugs pass");

        // 2. Env gate: ISCC/csc/VSTOInstaller
        // from env/registry fully qualified.
        check(runtimePolicy.Contains("ui1007d27") &&
              runtimePolicy.Contains(
                  "${env:ProgramFiles(x86)} -notmatch") &&
              setupPs.Contains("ui1007d27") &&
              setupPs.Contains(
                  "${env:ProgramFiles(x86)} -notmatch") &&
              workspaceStartup.Contains("ui1007d27") &&
              workspaceStartup.Contains(
                  "$env:WINDIR -notmatch") &&
              vstoTrust.Contains("ui1007d27") &&
              vstoTrust.Contains(
                  "$folder -match '^[A-Za-z]:[\\\\/]|^\\\\\\\\'") &&
              vstoTrust.Contains(
                  "$candidate -match '^[A-Za-z]:[\\\\/]|^\\\\\\\\'") &&
              !vstoTrust.Contains("IsPathRooted($candidate)"),
            "ui1007d27: ISCC/csc/VSTO env fully qualified");

        // 3. Fallback-log remaining path:
        // bugFile label follows actual LogDir.
        check(iss.Contains("ui1007d27") &&
              iss.Contains("BugFileLabel") &&
              iss.Contains(
                  "'app\\\\logs\\\\omnix-bugs.json'") &&
              iss.Contains(
                  "'%LOCALAPPDATA%\\\\OMNIX\\\\logs\\\\omnix-bugs.json'") &&
              !iss.Contains(
                  "\"bugFile\": \"%LOCALAPPDATA%") &&
              iss.Contains("Fallback helper-log segment"),
            "ui1007d27: bugFile label follows fallback log dir");

        // 4. RTL hunt: astral/BMP enclosed
        // Latin/CJK vote LTR even in a fa UI,
        // majority counts astral enclosed;
        // RTL/fa/en kept.
        check(!TextDirection.IsRtl(
                  "\U0001F110\U0001F111", true) &&
              !TextDirection.IsRtl(
                  "\U0001F170\U0001F171", true) &&
              !TextDirection.IsRtl(
                  "\U0001F191\U0001F192", true) &&
              TextDirection.IsStrongLtr('\u3210') &&
              TextDirection.IsStrongLtr('\u3260') &&
              TextDirection.IsStrongLtr('\u3300') &&
              TextDirection.IsStrongLtr('\u3380') &&
              !TextDirection.IsRtl(
                  "\U0001F130\U0001F131 س", true) &&
              TextDirection.IsRtl(
                  "\U0001E900\U0001E901", false) &&
              TextDirection.IsRtl("سلام دنیا", false) &&
              !TextDirection.IsRtl("hello world", true) &&
              TextDirection.IsRtl("۱۲۳", true) &&
              !TextDirection.IsRtl("123", false),
            "ui1007d27: enclosed Latin/CJK LTR vote, RTL kept");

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
            "ui1007d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1007d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1007d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui1007d27 pin: masked API key with eye toggle");
        var en = Strings(enXml);
        var fa = Strings(faXml);
        bool parity = en.Count == 412 && fa.Count == 412;
        foreach (var kv in en)
        {
            string faValue;
            if (!fa.TryGetValue(kv.Key, out faValue) ||
                Placeholders(kv.Value) !=
                Placeholders(faValue))
                parity = false;
        }
        check(parity,
            "ui1007d27 pin: fa/en 412 keys, placeholder parity");
    }
}
