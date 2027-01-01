// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 07:07 Kabul (base d6cc3db ui0637d27):
//  1. Enclosed symbols: U+1F16D CIRCLED CC
//     folds to CC (clear text) in trainer+
//     collector; U+1F16E circled-C-backslash,
//     U+1F16F circled human, U+1F18A crossed
//     squared P and U+1F1AD mask-work are
//     ambiguous, stay symbols like U+1F19C.
//     Corpus 0x each, split unchanged.
//  2. Installer extension precision: generic
//     .txt/.json/.bat/.ps1/.lic/.cer sweep
//     extensions let OMNIX-notes.txt (user
//     file in an allowed folder) be swept;
//     only exact OMNIX-payload-manifest.txt,
//     OMNIX-build-identity.json,
//     OMNIX-Diagnose.bat, OMNIX.cer (root)
//     plus OMNIX. code names (.dll/.vsto/
//     .manifest/.dll.config) sweep now.
//     Package guard mirrors it.
//  3. Collector/SettingsInput parity:
//     Notion ntn_, Apify apify_api_ and
//     dbt Cloud dbtc_ shapes were rejected
//     by the collector but recorded verbatim
//     by SettingsInput; length-gated parity
//     (short slugs pass, corpus 0 FP).
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark)
//     with day/night theme key parity,
//     Waiting for model only, Ctrl+C stop
//     present and no Stop button, no
//     switch-provider dialog text, masked
//     API key with eye toggle, fa/en 412
//     keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

internal static class BughuntUi0707d27Tests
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

    private static string Toks(string text)
    {
        return string.Join("|", TrainingModes.Tokenize(text));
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
        check(root != null, "ui0707d27: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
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

        // 1. Enclosed symbols: U+1F16D folds
        // to CC; U+1F16E/1F16F/1F18A/1F1AD
        // stay symbols; corpus 0x each.
        check(TrainingModes.Normalize(
                  "a\U0001F16Db") == "accb" &&
              Toks("a \U0001F16D b") == "a|cc|b" &&
              TrainingModes.Normalize(
                  "a\U0001F16Eb") == "a\U0001F16Eb" &&
              TrainingModes.Normalize(
                  "a\U0001F16Fb") == "a\U0001F16Fb" &&
              TrainingModes.Normalize(
                  "a\U0001F18Ab") == "a\U0001F18Ab" &&
              TrainingModes.Normalize(
                  "a\U0001F1ADb") == "a\U0001F1ADb" &&
              Toks("a\U0001F16Eb") == "a|b" &&
              Toks("a\U0001F16Fb") == "a|b" &&
              Toks("a\U0001F18Ab") == "a|b" &&
              Toks("a\U0001F1ADb") == "a|b" &&
              ingest.Contains("0x1f16d") &&
              !ingest.Contains("0x1f16e") &&
              !ingest.Contains("0x1f16f") &&
              !ingest.Contains("0x1f18a") &&
              !ingest.Contains("0x1f1ad"),
            "ui0707d27: circled CC folds, ambiguous symbols stay");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0707d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer extension precision:
        // exact generic-extension artifacts at
        // root + OMNIX. code names only;
        // OMNIX-notes.txt/.json/.bat/.ps1/.lic
        // and OMNIX-notes.dll refused; package
        // guard mirrors; earlier guards kept.
        string pkg = Read(root, "build", "package.ps1");
        check(iss.Contains(
                  "Extension precision segment") &&
              iss.Contains("(ui0707d27)") &&
              iss.Contains(
                  "'omnix-payload-manifest.txt'") &&
              iss.Contains(
                  "'omnix-build-identity.json'") &&
              iss.Contains("'omnix-diagnose.bat'") &&
              iss.Contains("'omnix.cer'") &&
              iss.Contains("'.dll.config'") &&
              !iss.Contains("Extensions[7]") &&
              pkg.Contains("ui0707d27") &&
              pkg.Contains("sweepExactOmnixNames") &&
              pkg.Contains("OMNIX-payload-manifest.txt") &&
              pkg.Contains("OMNIX-build-identity.json") &&
              pkg.Contains("OMNIX-Diagnose.bat") &&
              pkg.Contains("StartsWith('omnix.')") &&
              iss.Contains(
                  "OMNIX subfolder shape segment") &&
              iss.Contains(
                  "Known payload name root segment") &&
              iss.Contains(
                  "Final-file OMNIX stem segment") &&
              iss.Contains("Seg <> 'fa-IR'") &&
              iss.Contains("SegCount > 4") &&
              iss.Contains(
                  "SegmentIsReservedDevice(Seg)"),
            "ui0707d27: installer extension precision, guards kept");
        // 3. Notion ntn_/Apify apify_api_/dbt
        // dbtc_ parity (collector already
        // rejects; SettingsInput recorded
        // verbatim; short slugs pass, corpus
        // 0 FP).
        check(ingest.Contains("ntn_[A-Za-z0-9]") &&
              ingest.Contains("apify_api_[A-Za-z0-9]") &&
              ingest.Contains("dbtc_[A-Za-z0-9_-]") &&
              settingsInput.Contains("\"ntn_\"") &&
              settingsInput.Contains("\"apify_api_\"") &&
              settingsInput.Contains("\"dbtc_\"") &&
              SettingsInput.SafeMonitorToken(
                  "ntn_" +
                  "aB3dE6gH9jK2mN5pQ8sT") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "apify_api_" +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "dbtc_" +
                  "aB3dE6gH9jK2mN5p") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "ntn_model") == "ntn_model" &&
              SettingsInput.SafeMonitorToken(
                  "apify_api_model") ==
                  "apify_api_model" &&
              SettingsInput.SafeMonitorToken(
                  "dbtc_model") == "dbtc_model",
            "ui0707d27: ntn_/apify_api_/dbtc_ parity");
        // 8. UI exact-rule pins + fa/en parity.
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
            "ui0707d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0707d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0707d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0707d27 pin: masked API key with eye toggle");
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
            "ui0707d27 pin: fa/en 412 keys, placeholder parity");
    }
}
