// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 05:07 Kabul (base ab43179 ui0437d27):
//  1. Last BMP numeral glyphs (backlog):
//     Bengali currency U+09F4-09F9, Oriya
//     fractions U+0B72-0B77, Telugu fraction
//     digits U+0C78-0C7E, Malayalam fractions
//     U+0D58-0D5E/U+0D73-0D78, Tibetan half
//     digits U+0F2A-0F33, Khmer lek attak
//     U+17F0-17F9, New Tai Lue tham U+19DA,
//     dingbat circled U+2776-2793, Coptic
//     fraction U+2CFD, ideographic annotation
//     U+3192-3195, parenthesized/circled
//     ideograph U+3220-3229/U+3280-3289,
//     North Indic fractions U+A830-A835,
//     Runic U+16EE-16F0, ideographic zero
//     U+3007, Hangzhou U+3021-3029/U+3038-303A
//     and Bamum U+A6E6-A6EF (140 No/Nl, the
//     last BMP ones surviving FormKC, dropped
//     by Tokenize/collector, reset SettingsInput
//     limit; corpus 0x, split unchanged). After
//     this no No/Nl remains unfolded anywhere.
//  2. Installer: hyphen wrong-name folder at
//     the correct depth passed ('ab-cd\...'
//     top, 'runtimes\abc-d12\...'); hyphen
//     folders are exactly fa-IR (depth 1) and
//     win-x64 (depth 2), closing the folder
//     allowlist. Earlier guards pinned.
//  3. Collector Sendbird/Mapbox sk.eyJ/Lob
//     live_/test_ hex40 token shapes (all
//     slipped the generic gate at probed
//     lengths, pk.eyJ public and short slugs
//     pass in collector, corpus 0 false
//     positives); SettingsInput parity
//     length-gated sk.eyj/live_/test_
//     (Sendbird already opaque-gated).
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark)
//     with day/night theme key parity,
//     Waiting for model only, Ctrl+C stop
//     present and no Stop button, no
//     switch-provider dialog text, masked
//     API key with eye toggle, fa/en 410
//     keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

internal static class BughuntUi0507d27Tests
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
        check(root != null, "ui0507d27: repo root found");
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

        // 1. Bengali/Oriya/Telugu/Malayalam folds.
        check(TrainingModes.Normalize(
                  "\u09F4\u09F7\u09F9") ==
                  "1\u2044161\u2044416" &&
              TrainingModes.Normalize(
                  "\u0B72\u0B77") ==
                  "1\u204443\u204416" &&
              TrainingModes.Normalize(
                  "\u0C78\u0C7B\u0C7E") == "033" &&
              TrainingModes.Normalize(
                  "\u0D58\u0D5E\u0D73\u0D78") ==
                  "1\u20441601\u204451\u204443\u204416" &&
              SettingsInput.ParseHistoryLimit(
                  "\u09F9", 500, 10, 5000) == 16 &&
              SettingsInput.ParseHistoryLimit(
                  "\u0C79\u0C7A", 500, 10, 5000) == 12,
            "ui0507d27: bengali/oriya/telugu/malayalam folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0507d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Tibetan/Khmer/Tai Lue/dingbat folds.
        check(TrainingModes.Normalize(
                  "\u0F2A\u0F33") ==
                  "1\u20442-1\u20442" &&
              TrainingModes.Normalize(
                  "\u17F0\u17F9\u19DA") == "091" &&
              TrainingModes.Normalize(
                  "\u2776\u277F\u2780\u2793") == "110110" &&
              Toks("a\u277Fb") == "a|10|b" &&
              SettingsInput.ParseHistoryLimit(
                  "\u17F2\u17F5", 500, 10, 5000) == 25 &&
              SettingsInput.ParseHistoryLimit(
                  "\u2777\u2778", 500, 10, 5000) == 23,
            "ui0507d27: tibetan/khmer/tailue/dingbat folds");

        // 3. Coptic/annotation/ideograph/North
        // Indic fraction folds.
        check(TrainingModes.Normalize(
                  "\u2CFD\u3192\u3195") ==
                  "1\u2044214" &&
              TrainingModes.Normalize(
                  "\u3220\u3229\u3280\u3289") == "110110" &&
              TrainingModes.Normalize(
                  "\uA830\uA835") ==
                  "1\u204443\u204416" &&
              SettingsInput.ParseHistoryLimit(
                  "\u3229\u3289", 500, 10, 5000) == 1010,
            "ui0507d27: coptic/annotation/ideograph folds");

        // 4. Runic/ideographic zero/Hangzhou/
        // Bamum folds.
        check(TrainingModes.Normalize(
                  "\u16EE\u16F0\u3007") == "17190" &&
              TrainingModes.Normalize(
                  "\u3021\u3029\u3038\u303A") == "191030" &&
              TrainingModes.Normalize(
                  "\uA6E6\uA6EF") == "10" &&
              SettingsInput.ParseHistoryLimit(
                  "\u16EE", 500, 10, 5000) == 17 &&
              SettingsInput.ParseHistoryLimit(
                  "\u3039", 500, 10, 5000) == 20 &&
              SettingsInput.ParseHistoryLimit(
                  "\uA6E8\uA6E9", 500, 10, 5000) == 34,
            "ui0507d27: runic/hangzhou/bamum folds");

        // 5. Installer exact hyphen-folder name
        // at depth; earlier guards pinned.
        check(iss.Contains(
                  "Exact hyphen folder name segment") &&
              iss.Contains("(ui0507d27)") &&
              iss.Contains("Seg <> 'fa-IR'") &&
              iss.Contains("Seg <> 'win-x64'") &&
              iss.Contains(
                  "Exact plain folder name segment") &&
              iss.Contains("Seg <> 'runtimes'") &&
              iss.Contains("Seg <> 'native'") &&
              iss.Contains(
                  "Plain folder depth segment") &&
              iss.Contains(
                  "Hyphen folder depth segment") &&
              iss.Contains(
                  "Plain folder length segment") &&
              iss.Contains(
                  "Mixed-case/win-tail folder segment") &&
              iss.Contains(
                  "Digit/hyphen-position folder segment") &&
              iss.Contains("Uppercase folder segment") &&
              iss.Contains("Length(Seg) > 8") &&
              iss.Contains(
                  "Multi-hyphen folder segment") &&
              iss.Contains("Underscored folder segment") &&
              iss.Contains("Dotted folder segment") &&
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
            "ui0507d27: installer exact hyphen name, guards kept");
        // 6. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("Sendbird") &&
              ingest.Contains("sk\\.eyJ") &&
              ingest.Contains(
                  "(?:live|test)_[0-9a-f]{40}") &&
              settingsInput.Contains("\"sk.eyj\"") &&
              settingsInput.Contains("\"live_\"") &&
              settingsInput.Contains("\"test_\"") &&
              SettingsInput.SafeMonitorToken(
                  "Sendbird" +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4xY7zA0bC3dE6") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "sk.eyJ1IjoiYSJ9." +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "live_" +
                  "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "test_" +
                  "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "live_model") == "live_model" &&
              SettingsInput.SafeMonitorToken(
                  "test_model") == "test_model" &&
              SettingsInput.SafeMonitorToken(
                  "sk.eyj-model") == "sk.eyj-model",
            "ui0507d27: collector sendbird/mapbox/lob shapes");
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
            "ui0507d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0507d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0507d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0507d27 pin: masked API key with eye toggle");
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
            "ui0507d27 pin: fa/en 410 keys, placeholder parity");
    }
}
