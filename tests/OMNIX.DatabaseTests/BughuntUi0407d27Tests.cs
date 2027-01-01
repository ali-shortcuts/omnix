// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 04:07 Kabul (base ea19b9e ui0337d27):
//  1. Astral numeral glyphs (backlog): Meroitic
//     Cursive U+109BC-109BD/U+109C0-109CF/
//     U+109D2-109FF, Brahmi U+11052-11065,
//     Sinhala archaic U+111E1-111F4 and Ahom
//     U+1173A-1173B (106 No) survive FormKC, so
//     Tokenize/collector dropped them and
//     SettingsInput reset the limit; corpus 0x,
//     split unchanged. U+109D0-109D1 unassigned,
//     logograms U+109BE-109BF stay letters.
//  2. Installer: plain 6/8-char folder at the
//     wrong depth passed ('native\...' at top,
//     'fa-IR\runtimes\...'); native shape sits
//     third under runtimes\win-x64 and runtimes
//     shape is top-level only. Earlier guards
//     stay pinned.
//  3. Collector Fastmail fmu1-, Honeybadger
//     hbp_, Retool retool_ak_ and Wix IST.
//     token shapes (all slipped the generic
//     gate at probed lengths, prose/short slugs
//     pass, corpus 0 false positives; Circle
//     TEST_API_KEY:/Mercury secret-token: were
//     already caught generically, not added);
//     SettingsInput parity prefixes fmu1-/
//     retool_ak_ plus length-gated hbp_/ist. .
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

internal static class BughuntUi0407d27Tests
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

        // 1. Meroitic astral numeral folds.
        check(TrainingModes.Normalize(
                  "\U000109BC\U000109BD") ==
                  "11\u2044121\u20442" &&
              TrainingModes.Normalize(
                  "\U000109C0\U000109C9\U000109CF") ==
                  "11070" &&
              TrainingModes.Normalize(
                  "\U000109D2\U000109DB\U000109E4" +
                  "\U000109ED\U000109F5") ==
                  "100100010000100000900000" &&
              TrainingModes.Normalize(
                  "\U000109F6\U000109FF") ==
                  "1\u20441210\u204412" &&
              Toks("a\U000109C0b") == "a|1|b" &&
              SettingsInput.ParseHistoryLimit(
                  "\U000109C0\U000109C1", 500, 10, 5000) == 12,
            "ui0407d27: meroitic folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0407d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Brahmi/Sinhala/Ahom folds.
        check(TrainingModes.Normalize(
                  "\U00011052\U0001105B\U00011065") ==
                  "1101000" &&
              TrainingModes.Normalize(
                  "\U000111E1\U000111EA\U000111F4") ==
                  "1101000" &&
              TrainingModes.Normalize(
                  "\U0001173A\U0001173B") == "1020" &&
              Toks("\U00011064") == "100" &&
              SettingsInput.ParseHistoryLimit(
                  "\U00011064", 500, 10, 5000) == 100 &&
              SettingsInput.ParseHistoryLimit(
                  "\U0001173A", 500, 10, 5000) == 10,
            "ui0407d27: brahmi/sinhala/ahom folds");

        // 3. Installer plain-folder depth
        // refusal; earlier guards pinned.
        check(iss.Contains(
                  "Plain folder depth segment") &&
              iss.Contains(
                  "Hyphen folder depth segment") &&
              iss.Contains("(ui0407d27)") &&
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
            "ui0407d27: installer plain-folder depth, guards kept");
        // 4. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("fmu1-") &&
              ingest.Contains("hbp_") &&
              ingest.Contains("retool_ak_") &&
              ingest.Contains("IST\\.") &&
              settingsInput.Contains("\"fmu1-\"") &&
              settingsInput.Contains("\"hbp_\"") &&
              settingsInput.Contains("\"retool_ak_\"") &&
              settingsInput.Contains("\"ist.\"") &&
              SettingsInput.SafeMonitorToken(
                  "fmu1-aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "hbp_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "retool_ak_aB3dE6gH9jK2mN5pQ8sT1v") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "IST.eyJhIjoiYjNjZDhlZzBoOWprMm0z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "hbp_model") == "hbp_model" &&
              SettingsInput.SafeMonitorToken(
                  "ist.model") == "ist.model",
            "ui0407d27: collector fastmail/honeybadger/retool/wix shapes");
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
            "ui0407d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0407d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0407d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0407d27 pin: masked API key with eye toggle");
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
            "ui0407d27 pin: fa/en 412 keys, placeholder parity");
    }
}
