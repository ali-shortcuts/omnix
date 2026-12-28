// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 03:37 Kabul (base b8d89b3 ui0307d27):
//  1. Astral numeral glyphs (backlog): Imperial
//     Aramaic U+10858-1085F, Palmyrene
//     U+10879-1087F, Nabataean U+108A7-108AF,
//     Hatran U+108FB-108FF, Phoenician
//     U+10916-1091B, Kharoshthi U+10A40-10A48,
//     Old South/North Arabian U+10A7D-10A7E/
//     U+10A9D-10A9F, Manichaean U+10AEB-10AEF,
//     Inscriptional Parthian/Pahlavi and Psalter
//     Pahlavi U+10B58-10B5F/U+10B78-10B7F/
//     U+10BA9-10BAF, Old Hungarian
//     U+10CFA-10CFF, Old Sogdian/Sogdian/
//     Chorasmian U+10F1D-10F26/U+10F51-10F54/
//     U+10FC5-10FCB (No) survive FormKC, so
//     Tokenize/collector dropped them and
//     SettingsInput reset the limit; corpus 0x,
//     split unchanged.
//  2. Installer: hyphen folder at the wrong
//     depth passed ('native\fa-IR\...',
//     'win-x64\...' at top, hyphen folder third);
//     fa-IR shape is the top-level locale folder
//     and win-x64 shape sits under runtimes.
//     Earlier guards stay pinned.
//  3. Collector Adafruit aio_, Branch
//     secret_live_/secret_test_, Clojars
//     CLOJARS_ and Ionic ion_ token shapes (all
//     slipped the generic gate at probed
//     lengths, prose/short slugs pass, corpus 0
//     false positives; Branch key_live_ is the
//     public app key, not added); SettingsInput
//     parity prefixes secret_live_/secret_test_/
//     clojars_ plus length-gated aio_/ion_.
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

internal static class BughuntUi0337d27Tests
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
        check(root != null, "ui0337d27: repo root found");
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

        // 1. Aramaic-cluster astral numeral folds.
        check(TrainingModes.Normalize(
                  "\U00010858\U0001085B\U0001085F") ==
                  "11010000" &&
              TrainingModes.Normalize(
                  "\U00010879\U0001087F\U000108A7" +
                  "\U000108AF\U000108FB\U000108FF") ==
                  "12011001100" &&
              TrainingModes.Normalize(
                  "\U00010916\U00010919\U0001091B") ==
                  "11003" &&
              Toks("a\U00010858b") == "a|1|b" &&
              SettingsInput.ParseHistoryLimit(
                  "\U00010858\U00010859", 500, 10, 5000) == 12,
            "ui0337d27: aramaic/palmyrene/nabataean/hatran/phoenician folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0337d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Kharoshthi/Arabian/Manichaean/Iranian/
        // Hungarian/Sogdian/Chorasmian folds.
        check(TrainingModes.Normalize(
                  "\U00010A40\U00010A47\U00010A48") ==
                  "110001\u20442" &&
              TrainingModes.Normalize(
                  "\U00010A7D\U00010A7E\U00010A9D" +
                  "\U00010A9F\U00010AEB\U00010AEF") ==
                  "1501201100" &&
              TrainingModes.Normalize(
                  "\U00010B58\U00010B5F\U00010B78" +
                  "\U00010B7F\U00010BA9\U00010BAF") ==
                  "11000110001100" &&
              TrainingModes.Normalize(
                  "\U00010CFA\U00010CFF\U00010F1D" +
                  "\U00010F25\U00010F26\U00010F51" +
                  "\U00010F54\U00010FC5\U00010FCB") ==
                  "1100011001\u2044211001100" &&
              Toks("\U00010BAF") == "100" &&
              SettingsInput.ParseHistoryLimit(
                  "\U00010BAF", 500, 10, 5000) == 100 &&
              SettingsInput.ParseHistoryLimit(
                  "\U00010F25", 500, 10, 5000) == 100,
            "ui0337d27: kharoshthi/arabian/manichaean/iranian/hungarian/sogdian folds");

        // 3. Installer hyphen-folder depth
        // refusal; earlier guards pinned.
        check(iss.Contains(
                  "Hyphen folder depth segment") &&
              iss.Contains("(ui0337d27)") &&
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
            "ui0337d27: installer hyphen-folder depth, guards kept");
        // 4. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("aio_") &&
              ingest.Contains("secret_(?:live|test)_") &&
              ingest.Contains("clojars_") &&
              ingest.Contains("ion_") &&
              settingsInput.Contains("\"aio_\"") &&
              settingsInput.Contains("\"secret_live_\"") &&
              settingsInput.Contains("\"secret_test_\"") &&
              settingsInput.Contains("\"clojars_\"") &&
              settingsInput.Contains("\"ion_\"") &&
              SettingsInput.SafeMonitorToken(
                  "aio_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "secret_live_aB3dE6gH9jK2mN5pQ8sT") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "secret_test_aB3dE6gH9jK2mN5pQ8sT") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "CLOJARS_aB3dE6gH9jK2mN5pQ8sT1v") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "ion_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "aio_model") == "aio_model" &&
              SettingsInput.SafeMonitorToken(
                  "ion_model") == "ion_model",
            "ui0337d27: collector adafruit/branch/clojars/ionic shapes");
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
            "ui0337d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0337d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0337d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0337d27 pin: masked API key with eye toggle");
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
            "ui0337d27 pin: fa/en 428 keys, placeholder parity");
    }
}
