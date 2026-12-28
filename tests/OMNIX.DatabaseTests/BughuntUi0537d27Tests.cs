// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 05:37 Kabul (base ab369b8 ui0507d27):
//  1. Non-No/Nl fold class (backlog): negative
//     circled Latin A-Z U+1F150-1F169, negative
//     squared A-Z U+1F170-1F189, squared word
//     abbreviations U+1F18B-1F18F/U+1F191-1F19A
//     (67 So) survive FormKC, dropped whole by
//     Tokenize/collector. Fold to letters like
//     the enclosed forms FormKC already folds;
//     corpus 0x, split unchanged.
//  2. Installer final-file segment precision
//     (backlog): PayloadNameAllowed accepted any
//     OMNIX-prefixed basename with a payload
//     extension ('omnixfoo.dll', 'omnix_foo.dll',
//     'omnix1.dll'), so a resealed manifest aimed
//     the sweep at a user file merely starting
//     with the brand; every documented OMNIX
//     payload name carries '.' or '-' after the
//     stem (OMNIX.Core.dll, OMNIX.cer,
//     OMNIX-payload-manifest.txt). Earlier folder
//     guards pinned.
//  3. Collector Missive missive_pat-/Plane
//     plane_api_/LiveChat dal: token shapes (all
//     slipped the generic gate at probed lengths,
//     short slugs pass, corpus 0 false positives);
//     SettingsInput length-gated prefix parity.
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark)
//     with day/night theme key parity,
//     Waiting for model only, Ctrl+C stop
//     present and no Stop button, no
//     switch-provider dialog text, masked
//     API key with eye toggle, fa/en 428
//     keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

internal static class BughuntUi0537d27Tests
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
        check(root != null, "ui0537d27: repo root found");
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

        // 1. Negative circled Latin folds.
        check(TrainingModes.Normalize(
                  "\U0001F150\U0001F169") == "az" &&
              TrainingModes.Normalize(
                  "\U0001F15C\U0001F15E") == "mo" &&
              Toks("a\U0001F151b") == "a|bb",
            "ui0537d27: negative circled latin folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0537d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Negative squared Latin folds.
        check(TrainingModes.Normalize(
                  "\U0001F170\U0001F189") == "az" &&
              TrainingModes.Normalize(
                  "\U0001F17E\U0001F17F") == "op" &&
              Toks("x\U0001F172y") == "x|cy",
            "ui0537d27: negative squared latin folds");

        // 3. Squared word abbreviation folds.
        check(TrainingModes.Normalize(
                  "\U0001F18B\U0001F18F") == "icwc" &&
              TrainingModes.Normalize(
                  "\U0001F191\U0001F197\U0001F198" +
                  "\U0001F19A") == "clok sos vs".Replace(" ", "") &&
              ingest.Contains("0x1f150") &&
              ingest.Contains("0x1f170") &&
              ingest.Contains("0x1f18b"),
            "ui0537d27: squared word folds, collector parity");

        // 4. Installer final-file OMNIX stem
        // separator; earlier guards pinned.
        check(iss.Contains(
                  "Final-file OMNIX stem segment") &&
              iss.Contains("(ui0537d27)") &&
              iss.Contains("Copy(BaseName, 6, 1)") &&
              iss.Contains(
                  "Exact hyphen folder name segment") &&
              iss.Contains("Seg <> 'fa-IR'") &&
              iss.Contains("Seg <> 'win-x64'") &&
              iss.Contains(
                  "Exact plain folder name segment") &&
              iss.Contains("Seg <> 'runtimes'") &&
              iss.Contains("Seg <> 'native'") &&
              iss.Contains("Length(Seg) > 64") &&
              iss.Contains("SegCount > 4") &&
              iss.Contains("SeenSegs") &&
              iss.Contains("Pos(':', Rel) > 0") &&
              iss.Contains(
                  "SegmentIsReservedDevice(Seg)") &&
              iss.Contains("(Ord(Seg[J]) >= 127)") &&
              iss.Contains(
                  "(Seg[Length(Seg)] = '.')") &&
              iss.Contains(
                  "(Seg[Length(Seg)] = ' ')"),
            "ui0537d27: installer final-file stem, guards kept");
        // 5. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("missive_pat-") &&
              ingest.Contains("plane_api_") &&
              ingest.Contains("dal:") &&
              settingsInput.Contains("\"missive_pat-\"") &&
              settingsInput.Contains("\"plane_api_\"") &&
              settingsInput.Contains("\"dal:\"") &&
              SettingsInput.SafeMonitorToken(
                  "missive_pat-" +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "plane_api_" +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "dal:" +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4xY7") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "plane_model") == "plane_model" &&
              SettingsInput.SafeMonitorToken(
                  "missive-model") == "missive-model",
            "ui0537d27: collector missive/plane/livechat shapes");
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
            "ui0537d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0537d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0537d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0537d27 pin: masked API key with eye toggle");
        var en = Strings(enXml);
        var fa = Strings(faXml);
        bool parity = en.Count == 428 && fa.Count == 428;
        foreach (var kv in en)
        {
            string faValue;
            if (!fa.TryGetValue(kv.Key, out faValue) ||
                Placeholders(kv.Value) !=
                Placeholders(faValue))
                parity = false;
        }
        check(parity,
            "ui0537d27 pin: fa/en 428 keys, placeholder parity");
    }
}
