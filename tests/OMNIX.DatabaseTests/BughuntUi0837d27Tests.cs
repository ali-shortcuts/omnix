// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 08:37 Kabul (base 53b6869 ui0807d27):
//  1. Secret shapes (backlog fsq3/ABSK):
//     Foursquare fsq3..., AWS Bedrock
//     long-term ABSK... (132 chars) and
//     short-term bedrock-api-key-... all
//     slipped the collector secret gate
//     (probe: secret-in-text never fired)
//     and recorded verbatim in
//     SettingsInput monitor tokens at
//     separator/short-body forms. Short
//     slugs pass, corpus 0 FP.
//  2. Upgrade orphan fallback logs: the
//     exact four {app}\logs helper logs
//     were swept only on identity-less
//     uninstall; an upgrade kept the
//     previous version's fallback logs
//     forever (append logs grew, stale
//     vsto-deployment.log read as
//     current). ssPostInstall sweeps the
//     exact four before this run's
//     helpers recreate what they need;
//     junctioned logs refused, user
//     files preserved.
//  3. Helper log-root env gate: the
//     three shipped helpers checked
//     IsPathRooted on the known folder
//     but used env LOCALAPPDATA as-is,
//     so a relative/drive-relative env
//     value wrote logs into a split-
//     brain tree no sweep reaches.
//     Fully-qualified env only, else
//     the {app}\logs fallback.
//  4. Pane RTL hunt: supplementary-
//     plane LTR scripts Linear B /
//     Lycian / Carian, Kana Extended-B,
//     Nyiakeng / Toto / Wancho and BMP
//     modifier tone/phonetic letters
//     had no strong-LTR vote, so such
//     an answer fell back to the fa UI
//     direction. RTL astral + fa/en
//     behaviour unchanged.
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

internal static class BughuntUi0837d27Tests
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
        check(root != null, "ui0837d27: repo root found");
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

        // 1. fsq3/ABSK/bedrock-api-key shapes:
        // collector exact shapes + SettingsInput
        // length-gated parity; short slugs pass.
        string fsq = "fsq3" +
            "aB3dE6gH9jK2mN5pQ8sT1vW4yZ7cF0hJ3lM6oR9uX";
        string absk = "ABSK" +
            "QmVkcm9ja0FQSUtleS1hYmNkKzEtYXQtMTIz" +
            "NDU2Nzg5MDEyOkZTMGk3aB3dE6gH9jK2mN5" +
            "pQ8sT1vW4yZ7cF0hJ3lM6oR9uX2aB4dE7gH" +
            "0jK3mN6pQ9sT2vW5yZ8";
        string bedrock = "bedrock-api-key-" +
            "YmVkcm9jay5hbWF6b25hd3MuY29t" +
            "aB3dE6gH9jK2mN5pQ8sT1vW4yZ7cF0hJ3lM6oR9uX";
        check(ingest.Contains("fsq3[A-Za-z0-9_-]{28,}") &&
              ingest.Contains("ABSK[A-Za-z0-9+/]{96,}") &&
              ingest.Contains(
                  "bedrock-api-key-[A-Za-z0-9+/=_-]{40,}") &&
              settingsInput.Contains("\"fsq3\"") &&
              settingsInput.Contains("\"absk\"") &&
              settingsInput.Contains(
                  "\"bedrock-api-key-\"") &&
              SettingsInput.SafeMonitorToken(fsq) ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(absk) ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(bedrock) ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken("fsq3abc") ==
                  "fsq3abc" &&
              SettingsInput.SafeMonitorToken("ABSKabc") ==
                  "ABSKabc" &&
              SettingsInput.SafeMonitorToken(
                  "bedrock-api-key-guide") ==
                  "bedrock-api-key-guide" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini",
            "ui0837d27: fsq3/ABSK/bedrock shapes, slugs pass");

        // 2. Upgrade orphan fallback logs swept
        // at ssPostInstall (before helpers run),
        // exact four names, junction refused;
        // uninstall segment kept.
        int iPost = iss.IndexOf("if CurStep = ssPostInstall",
            StringComparison.Ordinal);
        int iSweep = iss.IndexOf(
            "Upgrade orphan fallback-log segment",
            StringComparison.Ordinal);
        int iClassify = iss.IndexOf(
            "classify-dev-cert.ps1') then",
            StringComparison.Ordinal);
        check(iPost >= 0 && iSweep > iPost &&
              iClassify > iSweep &&
              iss.Contains("ui0837d27") &&
              iss.Contains(
                  "'\\logs\\vsto-deployment.log'") &&
              iss.Contains(
                  "'\\logs\\install-debug.log'") &&
              iss.Contains(
                  "'\\logs\\post-install-verify.log'") &&
              iss.Contains(
                  "'\\logs\\install-events.jsonl'") &&
              iss.Contains(
                  "Fallback helper-log segment") &&
              iss.Contains("Exact code-name segment") &&
              iss.Contains("Seg <> 'fa-IR'"),
            "ui0837d27: upgrade orphan logs swept, guards kept");

        // 3. Helper env LOCALAPPDATA must be
        // fully qualified (drive or UNC) in all
        // three shipped helpers, else {app}\logs.
        check(vstoTrust.Contains("ui0837d27") &&
              verify.Contains("ui0837d27") &&
              removeCert.Contains("ui0837d27") &&
              vstoTrust.Contains(
                  "$env:LOCALAPPDATA -notmatch") &&
              verify.Contains(
                  "$env:LOCALAPPDATA -notmatch") &&
              removeCert.Contains(
                  "$env:LOCALAPPDATA -notmatch"),
            "ui0837d27: helper env log root fully qualified");

        // 4. RTL hunt: astral LTR scripts vote
        // LTR even in a fa UI; astral RTL and
        // fa/en prose unchanged; digits neutral.
        check(!TextDirection.IsRtl(
                  "\U00010000\U00010001\U00010002", true) &&
              !TextDirection.IsRtl(
                  "\U00010280\U00010281", true) &&
              !TextDirection.IsRtl(
                  "\U000102A0\U000102A1", true) &&
              !TextDirection.IsRtl(
                  "\U0001AFF1\U0001AFF2", true) &&
              !TextDirection.IsRtl(
                  "\U0001E100\U0001E101", true) &&
              !TextDirection.IsRtl(
                  "\U0001E290\U0001E291", true) &&
              !TextDirection.IsRtl(
                  "\U0001E2C0\U0001E2C1", true) &&
              TextDirection.IsStrongLtr('\uA700') &&
              TextDirection.IsStrongLtr('\u1D80') &&
              TextDirection.IsRtl(
                  "\U0001E900\U0001E901", false) &&
              TextDirection.IsRtl("سلام دنیا", false) &&
              !TextDirection.IsRtl("hello world", true) &&
              TextDirection.IsRtl("۱۲۳", true) &&
              !TextDirection.IsRtl("123", false),
            "ui0837d27: astral LTR scripts vote, RTL kept");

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
            "ui0837d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0837d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0837d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0837d27 pin: masked API key with eye toggle");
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
            "ui0837d27 pin: fa/en 410 keys, placeholder parity");
    }
}
