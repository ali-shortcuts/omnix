// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 08:07 Kabul (base d1eb1f6 ui0737d27):
//  1. Systematic fold diff both ways:
//     trainer 483 explicit folds, 0 real
//     collector gaps; collector 2393 folds,
//     exactly 6 gaps, one root class: Greek
//     fraction signs U+10140/10141/10175/
//     10176/10177/10178 carried a double-
//     escaped literal backslash-u2044 value
//     in the collector table, so collector
//     norm keyed 'a1 u20444b' apart from the
//     trainer/plain 'a1/4b' (fraction slash).
//     Corpus 0x each.
//  2. Installer helper-log completeness:
//     shipped helpers fall back to
//     {app}\logs\*.log (vsto-deployment,
//     install-debug, post-install-verify)
//     when LocalAppData is unusable; the
//     identity-less targeted sweep never
//     removed them (runtime files, not in
//     the payload manifest), stranding the
//     folder. Exact four names sweep now,
//     logs folder pruned only when empty,
//     user logs\ files preserved.
//  3. Secret shapes: PGP PRIVATE KEY BLOCK
//     armor header slipped the PRIVATE KEY
//     gate (BLOCK suffix); Xendit
//     xnd_production_ secret slipped at
//     short body (only xnd_development_ was
//     gated, production caught incidentally
//     via ion_ inside); Radar prj_*_sk_
//     secret slipped under 32 body. Public
//     xnd_public_/prj_*_pk_/PGP PUBLIC pass,
//     short slugs pass, corpus 0 FP.
//     SettingsInput length-gated parity.
//  4. UI exact-rule pins (Ali): top row
//     Chat|Templates|Settings|menu only, no
//     OMNIX label, black chat background
//     (dark) with day/night theme key
//     parity, Waiting for model only,
//     Ctrl+C stop present and no Stop
//     button, no switch-provider dialog
//     text, masked API key with eye toggle,
//     fa/en 410 keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

internal static class BughuntUi0807d27Tests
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
        check(root != null, "ui0807d27: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string pkg = Read(root, "build", "package.ps1");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string settingsInput = Read(root, "src",
            "OMNIX.Core", "Ui", "SettingsInput.cs");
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

        // 1. Greek fraction fold parity: trainer
        // folds to 1<fraction slash>4 etc; the
        // collector table must carry the same
        // single-escaped values, no literal
        // backslash-u2044 text anywhere.
        check(TrainingModes.Normalize(
                  "a\U00010140b") == "a1\u20444b" &&
              TrainingModes.Normalize(
                  "a\U00010141b") == "a1\u20442b" &&
              TrainingModes.Normalize(
                  "a\U00010175b") == "a1\u20442b" &&
              TrainingModes.Normalize(
                  "a\U00010176b") == "a1\u20442b" &&
              TrainingModes.Normalize(
                  "a\U00010177b") == "a2\u20443b" &&
              TrainingModes.Normalize(
                  "a\U00010178b") == "a3\u20444b" &&
              ingest.Contains(
                  "'1\\u20444', '1\\u20442', '1', '5'") &&
              !ingest.Contains("\\\\u2044"),
            "ui0807d27: Greek fraction fold parity, no literal escape");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0807d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer fallback helper logs:
        // exact four {app}\logs names swept by
        // the targeted sweep, folder pruned
        // only when empty; earlier guards kept.
        check(iss.Contains("ui0807d27") &&
              iss.Contains(
                  "'\\logs\\vsto-deployment.log'") &&
              iss.Contains(
                  "'\\logs\\install-debug.log'") &&
              iss.Contains(
                  "'\\logs\\post-install-verify.log'") &&
              iss.Contains(
                  "'\\logs\\install-events.jsonl'") &&
              iss.Contains("Fallback helper-log segment") &&
              pkg.Contains("ui0807d27") &&
              iss.Contains("Exact code-name segment") &&
              iss.Contains("Extension precision segment") &&
              iss.Contains("OMNIX subfolder shape segment") &&
              iss.Contains("Known payload name root segment") &&
              iss.Contains("Seg <> 'fa-IR'") &&
              iss.Contains("SegCount > 4") &&
              iss.Contains("SegmentIsReservedDevice(Seg)"),
            "ui0807d27: installer fallback logs swept, guards kept");

        // 3. Secret shapes: collector exact
        // shapes + SettingsInput length-gated
        // parity; public keys and short slugs
        // pass, corpus 0 FP.
        check(ingest.Contains("(?: BLOCK)?-----") &&
              // Ingest spelling is the ui1837d26 form
              // (same language as xnd_(?:development|
              // production)_; that literal hid the
              // xnd_development_ needle ui1837 pins).
              ingest.Contains(
                  "(?:xnd_development_|xnd_production_)") &&
              ingest.Contains(
                  "prj_(?:live|test)_sk_") &&
              settingsInput.Contains(
                  "\"xnd_production_\"") &&
              settingsInput.Contains(
                  "\"xnd_development_\"") &&
              settingsInput.Contains(
                  "\"prj_live_sk_\"") &&
              settingsInput.Contains(
                  "\"prj_test_sk_\"") &&
              SettingsInput.SafeMonitorToken(
                  "xnd_production_aB3dE6gH9jK2mN5p") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "xnd_development_aB3dE6gH9jK2mN5pQ") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "prj_live_sk_aB3dE6gH9jK2mN5p") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "prj_test_sk_aB3dE6gH9jK2mN5p") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "xnd_public_aB3dE6gH9jK2mN5pQ8sT") ==
                  "xnd_public_aB3dE6gH9jK2mN5pQ8sT" &&
              SettingsInput.SafeMonitorToken(
                  "prj_live_pk_aB3dE6gH9jK2mN5p") ==
                  "prj_live_pk_aB3dE6gH9jK2mN5p" &&
              SettingsInput.SafeMonitorToken(
                  "xnd_production_report") ==
                  "xnd_production_report" &&
              SettingsInput.SafeMonitorToken(
                  "prj_live_sk_guide") ==
                  "prj_live_sk_guide" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini",
            "ui0807d27: PGP/Xendit/Radar shapes, public pass");

        // 4. UI exact-rule pins + fa/en parity.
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
            "ui0807d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0807d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0807d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0807d27 pin: masked API key with eye toggle");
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
            "ui0807d27 pin: fa/en 410 keys, placeholder parity");
    }
}
