// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 06:07 Kabul (base 90e08e8 ui0537d27):
//  1. Regional-indicator/letterlike folds
//     (backlog): RI A-Z U+1F1E6-1F1FF (26 So)
//     and 16 letterlike survivors U+2114/2117/
//     2118/211E/211F/2123/2125/2129/212E/2132/
//     213A/2141-2144/214E survive FormKC;
//     Tokenize/collector dropped them whole
//     (turned F kept as a distinct letter).
//     Fold to their letters; corpus 0x,
//     split unchanged.
//  2. Installer known names in subfolders
//     (backlog): PayloadNameAllowed judged a
//     subdir line by basename only, so a
//     resealed 'fa-IR\readme-first.txt' or
//     'runtimes\win-x64\native\newtonsoft.
//     json.dll' aimed the sweep at a user file
//     in a subfolder; every known helper/
//     dependency ships flat at payload root
//     (only OMNIX* satellite/native files sit
//     in subfolders). Known names root-only,
//     package guard mirrors it. Earlier
//     guards pinned.
//  3. Collector Flagsmith ser./GrowthBook
//     secret_/Kit kit_ token shapes (ser. and
//     secret_ slipped the generic gate at
//     probed lengths, kit_ at every probed
//     length; short slugs pass, corpus 0
//     false positives); SettingsInput
//     length-gated prefix parity (all three
//     recorded verbatim before).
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

internal static class BughuntUi0607d27Tests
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
        check(root != null, "ui0607d27: repo root found");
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

        // 1. Regional-indicator Latin folds.
        check(TrainingModes.Normalize(
                  "\U0001F1E6\U0001F1FF") == "az" &&
              TrainingModes.Normalize(
                  "\U0001F1E6\U0001F1EB") == "af" &&
              Toks("a\U0001F1E7b") == "a|bb",
            "ui0607d27: regional indicator latin folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0607d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Letterlike survivor folds.
        check(TrainingModes.Normalize(
                  "\u2114\u2117\u2118") == "lbpp" &&
              TrainingModes.Normalize(
                  "\u211E\u211F\u2123\u2125") == "rxrvoz" &&
              TrainingModes.Normalize(
                  "\u2129\u212E\u2132\u213A") == "iefq" &&
              TrainingModes.Normalize(
                  "\u2141\u2142\u2143\u2144\u214E") ==
                  "gllyf" &&
              Toks("x\u211Ey") == "x|rxy" &&
              ingest.Contains("0x1f1e6") &&
              ingest.Contains("0x2114") &&
              ingest.Contains("0x214e"),
            "ui0607d27: letterlike folds, collector parity");

        // 3. Installer known names root-only;
        // earlier guards pinned.
        string pkg = Read(root, "build", "package.ps1");
        check(iss.Contains(
                  "Known payload name root segment") &&
              iss.Contains("(ui0607d27)") &&
              iss.Contains("LastSlash <> 0") &&
              pkg.Contains("ui0607d27") &&
              iss.Contains(
                  "Final-file OMNIX stem segment") &&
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
            "ui0607d27: installer known root-only, guards kept");
        // 4. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("ser\\.") &&
              ingest.Contains("secret_[A-Za-z0-9]") &&
              ingest.Contains("kit_") &&
              settingsInput.Contains("\"ser.\"") &&
              settingsInput.Contains("\"secret_\"") &&
              settingsInput.Contains("\"kit_\"") &&
              SettingsInput.SafeMonitorToken(
                  "ser." +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4xY7zA0") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "secret_" +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4xY7") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "kit_" +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4xY7zA0") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "ser.model") == "ser.model" &&
              SettingsInput.SafeMonitorToken(
                  "secret_model") == "secret_model" &&
              SettingsInput.SafeMonitorToken(
                  "kit-model") == "kit-model",
            "ui0607d27: collector flagsmith/growthbook/kit shapes");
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
            "ui0607d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0607d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0607d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0607d27 pin: masked API key with eye toggle");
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
            "ui0607d27 pin: fa/en 412 keys, placeholder parity");
    }
}
