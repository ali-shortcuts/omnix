// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 09:07 Kabul (base 20555b6 ui0837d27):
//  1. Secret shapes: OneSignal org key
//     os_v2_org_ (app key was gated, org
//     sibling slipped), Ory OAuth/refresh
//     ory_at_/ory_rt_ beside ory_pat_,
//     Doppler service-account dp.sa.<env>.
//     beside dp.st./ct./pt./scim/audit all
//     slipped the collector gate and
//     recorded verbatim in SettingsInput
//     (os_v2_app_ too). Short slugs pass,
//     corpus 0 FP.
//  2. Maintenance env gate (backlog):
//     install-maintenance-task and
//     office-registration-maintenance
//     rebuilt defaults only when env
//     LOCALAPPDATA was unset/root-relative;
//     a relative/drive-relative env (known
//     folder unusable) wrote reports /
//     scanned a split-brain tree relative
//     to the logon cwd, and a relative
//     USERPROFILE rebuilt the same way.
//     Root-relative known folder also
//     passed IsPathRooted in both plus
//     the three shipped helpers.
//     Fully-qualified only, else rebuild
//     from fully-qualified USERPROFILE
//     or fail closed.
//  3. Fallback logs other path: Setup's
//     own InstallLog/InstallBugEvent/
//     evidence wrote to localappdata
//     OMNIX logs unguarded; an empty or
//     root-relative known folder put
//     install-debug.log/install-events
//     (+rotated .1)/omnix-bugs.json/
//     pre-managed-evidence.json in a
//     root-relative tree no sweep
//     reaches. InstallerLogDir falls
//     back to app logs (fully-qualified
//     app only) and both fallback sweeps
//     delete the exact seven names.
//  4. Pane RTL hunt: Letterlike symbols
//     (real/ell/alef) and astral Gurung
//     Khema and Ol Onal had no strong-LTR
//     vote, so such an answer fell back
//     to the fa UI direction. RTL astral
//     + fa/en behaviour unchanged.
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

internal static class BughuntUi0907d27Tests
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
        check(root != null, "ui0907d27: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string settingsInput = Read(root, "src",
            "OMNIX.Core", "Ui", "SettingsInput.cs");
        string vstoTrust = Read(root, "build",
            "install-vsto-trust.ps1");
        string verify = Read(root, "build",
            "post-install-verify.ps1");
        string removeCert = Read(root, "build",
            "remove-dev-cert.ps1");
        string maintTask = Read(root, "build",
            "install-maintenance-task.ps1");
        string maintScan = Read(root, "build",
            "office-registration-maintenance.ps1");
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

        // 1. os_v2_org/ory_at/ory_rt/dp.sa
        // shapes: collector exact shapes +
        // SettingsInput length-gated parity
        // (os_v2_app_ too); short slugs pass.
        string osOrg = "os_v2_org_" +
            "aB3dE6gH9jK2mN5pQ8sT1vW4";
        string osApp = "os_v2_app_" +
            "aB3dE6gH9jK2mN5pQ8sT1vW4";
        string oryAt = "ory_at_" +
            "aB3dE6gH9jK2mN5pQ8sT1vW4yZ7cF";
        string oryRt = "ory_rt_" +
            "aB3dE6gH9jK2mN5pQ8sT1vW4yZ7cF";
        string dpSa = "dp.sa.prd." +
            "aB3dE6gH9jK2mN5pQ8sT1vW4";
        check(ingest.Contains("os_v2_org_") &&
              ingest.Contains("ory_(?:at|rt)_") &&
              ingest.Contains("dp\\.sa\\.") &&
              settingsInput.Contains("\"os_v2_org_\"") &&
              settingsInput.Contains("\"os_v2_app_\"") &&
              settingsInput.Contains("\"ory_at_\"") &&
              settingsInput.Contains("\"ory_rt_\"") &&
              settingsInput.Contains("\"dp.sa.\"") &&
              SettingsInput.SafeMonitorToken(osOrg) ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(osApp) ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(oryAt) ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(oryRt) ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(dpSa) ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "os_v2_org_abc") == "os_v2_org_abc" &&
              SettingsInput.SafeMonitorToken(
                  "ory_at_guide") == "ory_at_guide" &&
              SettingsInput.SafeMonitorToken(
                  "dp.sa.guide") == "dp.sa.guide" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini",
            "ui0907d27: os_v2_org/ory/dp.sa shapes, slugs pass");

        // 2. Maintenance env gate: relative or
        // drive-relative LOCALAPPDATA/USERPROFILE
        // and root-relative known folder must
        // not split the report/scan tree, in
        // both maintenance scripts; helpers'
        // known folder fully qualified too.
        check(maintTask.Contains("ui0907d27") &&
              maintScan.Contains("ui0907d27") &&
              maintTask.Contains(
                  "$env:LOCALAPPDATA -notmatch") &&
              maintScan.Contains(
                  "$env:LOCALAPPDATA -notmatch") &&
              maintTask.Contains(
                  "$env:USERPROFILE -notmatch") &&
              maintScan.Contains(
                  "$env:USERPROFILE -notmatch") &&
              maintTask.Contains(
                  "$knownLocalAppData -match") &&
              maintScan.Contains(
                  "$knownLocalAppData -match") &&
              vstoTrust.Contains(
                  "$knownLocalAppData -match") &&
              verify.Contains(
                  "$knownLocalAppData -match") &&
              removeCert.Contains(
                  "$knownLocalAppData -match"),
            "ui0907d27: maintenance env fully qualified");

        // 3. Setup fallback logs: InstallerLogDir
        // guards localappdata, falls back to
        // app logs; both sweeps delete the
        // exact seven fallback names incl.
        // rotated .1/evidence/bug file.
        int iPost = iss.IndexOf("if CurStep = ssPostInstall",
            StringComparison.Ordinal);
        int iSweep = iss.IndexOf(
            "Upgrade orphan fallback-log segment",
            StringComparison.Ordinal);
        check(iss.Contains("function InstallerLogDir") &&
              iss.Contains("ui0907d27") &&
              iPost >= 0 && iSweep > iPost &&
              iss.Contains(
                  "'\\logs\\install-events.jsonl.1'") &&
              iss.Contains(
                  "'\\logs\\pre-managed-evidence.json'") &&
              iss.Contains(
                  "'\\logs\\omnix-bugs.json'") &&
              iss.Contains(
                  "'\\logs\\vsto-deployment.log'") &&
              iss.Contains("Fallback helper-log segment") &&
              iss.Contains("Exact code-name segment"),
            "ui0907d27: setup fallback logs swept, guards kept");

        // 4. RTL hunt: letterlike/circled/astral
        // LTR scripts vote LTR even in a fa UI;
        // astral RTL and fa/en prose unchanged;
        // digits neutral.
        check(TextDirection.IsStrongLtr('\u211D') &&
              TextDirection.IsStrongLtr('\u2113') &&
              TextDirection.IsStrongLtr('\u2135') &&
              TextDirection.IsStrongLtr('\u24B6') &&
              TextDirection.IsStrongLtr('\u24CF') &&
              !TextDirection.IsRtl(
                  "\U00016100\U00016101", true) &&
              !TextDirection.IsRtl(
                  "\U0001E5D0\U0001E5D1", true) &&
              TextDirection.IsRtl(
                  "\U0001E900\U0001E901", false) &&
              TextDirection.IsRtl("سلام دنیا", false) &&
              !TextDirection.IsRtl("hello world", true) &&
              TextDirection.IsRtl("۱۲۳", true) &&
              !TextDirection.IsRtl("123", false),
            "ui0907d27: letterlike/astral LTR vote, RTL kept");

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
            "ui0907d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0907d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0907d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0907d27 pin: masked API key with eye toggle");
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
            "ui0907d27 pin: fa/en 410 keys, placeholder parity");
    }
}
