// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 04:37 Kabul (base 425c2d9 ui0407d27):
//  1. Last 92 astral numeral glyphs (backlog):
//     Warang Citi U+118EA-118F2, Bhaiksuki
//     U+11C5A-11C6C, Tamil fractions
//     U+11FC0-11FD4, Pahawh Hmong U+16B5B-16B61,
//     Medefaidrin U+16E80-16E96 and dingbat
//     U+1F100-1F10C (92 No; dingbat comma/full-
//     stop already FormKC in trainer/collector,
//     circled zero survives, SettingsInput had
//     no FormKC) dropped/reset before; corpus
//     0x, split unchanged. After this no astral
//     No/Nl remains unfolded.
//  2. Installer: plain wrong-name folder at the
//     correct depth passed ('abcdefgh\...' top,
//     'runtimes\win-x64\abcdef\...'); plain
//     folders are exactly runtimes (depth 1) and
//     native (depth 3). Earlier guards pinned.
//  3. Collector sktsec_/pat./v2x/rc_/cpk_/pl_/
//     tly- token shapes (all slipped the generic
//     gate at probed lengths, prose/short slugs
//     pass, corpus 0 false positives);
//     SettingsInput parity sktsec_ plus length-
//     gated pat./v2x/rc_/cpk_/pl_/tly- .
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

internal static class BughuntUi0437d27Tests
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
        check(root != null, "ui0407d27: repo root found");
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

        // 1. Warang Citi/Bhaiksuki folds.
        check(TrainingModes.Normalize(
                  "\U000118EA\U000118F2") == "1090" &&
              TrainingModes.Normalize(
                  "\U00011C5A\U00011C63\U00011C6C") ==
                  "110100" &&
              Toks("a\U000118EAb") == "a|10|b" &&
              SettingsInput.ParseHistoryLimit(
                  "\U000118EB", 500, 10, 5000) == 20 &&
              SettingsInput.ParseHistoryLimit(
                  "\U00011C64", 500, 10, 5000) == 20,
            "ui0437d27: warang/bhaiksuki folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0437d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Tamil fraction/Pahawh Hmong folds.
        check(TrainingModes.Normalize(
                  "\U00011FC0\U00011FD0\U00011FD4") ==
                  "1\u20443201\u204441\u2044320" &&
              TrainingModes.Normalize(
                  "\U00016B5B\U00016B5D\U00016B61") ==
                  "10100001000000000000" &&
              SettingsInput.ParseHistoryLimit(
                  "\U00016B5C", 500, 10, 5000) == 100,
            "ui0437d27: tamil/pahawh folds");

        // 3. Medefaidrin/dingbat folds.
        check(TrainingModes.Normalize(
                  "\U00016E80\U00016E89\U00016E8A" +
                  "\U00016E93\U00016E96") == "0910193" &&
              TrainingModes.Normalize(
                  "\U0001F100\U0001F102\U0001F10B" +
                  "\U0001F10C") == "0.1,00" &&
              Toks("a\U00016E81b") == "a|1|b" &&
              SettingsInput.ParseHistoryLimit(
                  "\U00016E81\U00016E82", 500, 10, 5000) == 12 &&
              SettingsInput.ParseHistoryLimit(
                  "\U0001F10A\U0001F10B", 500, 10, 5000) == 90,
            "ui0437d27: medefaidrin/dingbat folds");

        // 4. Installer exact plain-folder name
        // at depth; earlier guards pinned.
        check(iss.Contains(
                  "Exact plain folder name segment") &&
              iss.Contains("(ui0437d27)") &&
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
            "ui0437d27: installer exact plain name, guards kept");
        // 5. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("sktsec_") &&
              ingest.Contains("pat\\.") &&
              ingest.Contains("v2x") &&
              ingest.Contains("rc_") &&
              ingest.Contains("cpk_") &&
              ingest.Contains("pl_") &&
              ingest.Contains("tly-") &&
              settingsInput.Contains("\"sktsec_\"") &&
              settingsInput.Contains("\"pat.\"") &&
              settingsInput.Contains("\"v2x\"") &&
              settingsInput.Contains("\"rc_\"") &&
              settingsInput.Contains("\"cpk_\"") &&
              settingsInput.Contains("\"pl_\"") &&
              settingsInput.Contains("\"tly-\"") &&
              SettingsInput.SafeMonitorToken(
                  "sktsec_aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "pat.aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "v2xaB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "rc_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "cpk_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "pl_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "tly-aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "pat.model") == "pat.model" &&
              SettingsInput.SafeMonitorToken(
                  "v2x-model") == "v2x-model" &&
              SettingsInput.SafeMonitorToken(
                  "rc_model") == "rc_model" &&
              SettingsInput.SafeMonitorToken(
                  "cpk_model") == "cpk_model" &&
              SettingsInput.SafeMonitorToken(
                  "pl_model") == "pl_model" &&
              SettingsInput.SafeMonitorToken(
                  "tly-model") == "tly-model",
            "ui0437d27: collector sktsec/pat/v2x/rc/cpk/pl/tly shapes");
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
            "ui0437d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0437d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0437d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0437d27 pin: masked API key with eye toggle");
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
            "ui0437d27 pin: fa/en 412 keys, placeholder parity");
    }
}
