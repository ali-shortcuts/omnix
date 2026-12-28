// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 01:07 Kabul (base 0466a4d ui0007d27):
//  1. Trainer/collector Latin Extended-E
//     U+AB30-U+AB44 (first foldable Latin block
//     past U+A800; the A800-AB2F scripts' digits
//     already fold as Nd) plus combining
//     Devanagari/Grantha digits U+A8E0-A8E9 /
//     U+11366-1136C (Mn, so the Nd fold missed
//     them and Tokenize/collector dropped them)
//     folded nowhere; corpus 0x, split unchanged.
//  2. Installer: non-final (folder) segment over
//     8 chars allowed while the longest payload
//     folder is runtimes (8); earlier multi-
//     hyphen/dotted/underscored-folder, segment-
//     cap/depth/repeat and trailing-dot/space,
//     ADS-colon, reserved and non-ASCII guards
//     stay pinned.
//  3. Collector crates.io cio, Yandex y0__,
//     Kaggle KGAT_, Fauna fnA, Akamai akab-,
//     Honeycomb hcmk_ and Roboflow rf_ token
//     shapes (all slipped the generic gate;
//     prose/short slugs pass, corpus 0 false
//     positives); SettingsInput parity prefixes.
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, masked API key with eye toggle,
//     fa/en 428 keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

internal static class BughuntUi0107d27Tests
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
        check(root != null, "ui0107d27: repo root found");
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

        // 1. Latin Extended-E folds U+AB30-U+AB44
        // (a-reversed-schwa and the OE forms expand)
        // + combining Devanagari/Grantha digits.
        check(TrainingModes.Normalize(
                  "\uAB30\uAB31\uAB32\uAB33" +
                  "\uAB34\uAB35\uAB36\uAB37" +
                  "\uAB38\uAB39\uAB3A\uAB3B" +
                  "\uAB3C\uAB3D\uAB3E\uAB3F") ==
                  "aaeeeefglllmnnooo" &&
              TrainingModes.Normalize(
                  "\uAB40\uAB41\uAB42" +
                  "\uAB43\uAB44") ==
                  "oeoeoeoeoe" &&
              Toks("a\uAB40b") == "aoeb" &&
              Toks("\uAB30\uAB3F") == "ao" &&
              TrainingModes.Normalize(
                  "\uA8E0\uA8E1\uA8E2\uA8E3\uA8E4" +
                  "\uA8E5\uA8E6\uA8E7\uA8E8\uA8E9") ==
                  "0123456789" &&
              TrainingModes.Normalize(
                  "\U00011366\U0001136C") == "06" &&
              Toks("\uA8E1\uA8E2") == "12" &&
              SettingsInput.ParseHistoryLimit(
                  "\uA8E1\uA8E2\uA8E3", 500, 10, 5000) ==
                  123 &&
              SettingsInput.ParseHistoryLimit(
                  "\U00011367\U00011368\U00011369",
                  500, 10, 5000) == 123,
            "ui0107d27: latin-ext-e/combining-digit folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0107d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer long-folder refusal; earlier
        // multi-hyphen/dotted/underscored-folder,
        // segment-
        // cap/depth/repeat, trailing-dot/space,
        // ADS-colon, reserved and non-ASCII guards
        // stay pinned.
        check(iss.Contains(
                  "Long folder segment") &&
              iss.Contains("(ui0107d27)") &&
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
            "ui0107d27: installer long folder, guards kept");
        // 3. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("KGAT_") &&
              ingest.Contains("y0__") &&
              ingest.Contains("akab-") &&
              ingest.Contains("hcmk_") &&
              ingest.Contains("rf_") &&
              ingest.Contains("cio") &&
              ingest.Contains("fnA") &&
              settingsInput.Contains("\"kgat_\"") &&
              settingsInput.Contains("\"y0__\"") &&
              settingsInput.Contains("\"akab-\"") &&
              settingsInput.Contains("\"hcmk_\"") &&
              SettingsInput.SafeMonitorToken(
                  "KGAT_aB3dE6gH9jK2mN5pQ8sT") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "y0__AgAAAAbKx9QwErTy1234") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "akab-aB3dE6gH9jK2mN5p-" +
                  "Q8sT1vW4xY7zA0bC") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "hcmk_aB3dE6gH9jK2mN5pQ8") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "rf_aB3dE6gH9jK2mN5pQ8sT1") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "cioaB3daB3daB3daB3daB3d" +
                  "aB3daB3daB3d") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "fnAEaB3dE6gH9jK2mN5pQ8sT" +
                  "1vW4xY7zA0bCdE") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "rf-detr-large") == "rf-detr-large",
            "ui0107d27: collector crates/yandex/kaggle/fauna shapes");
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
            "ui0107d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0107d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0107d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0107d27 pin: masked API key with eye toggle");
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
            "ui0107d27 pin: fa/en 428 keys, placeholder parity");
    }
}
