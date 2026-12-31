// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 23:37 Kabul (base 6bba3e7 ui2237d26):
//  1. Trainer/collector stroke/glottal/old-
//     polish/anglicana/palatal-hook/stroke-
//     overlay/closed-insular/double-thorn/
//     double-wynn/middle-scots/sigmoid Latin
//     U+A7B8-A7CA + U+A7D0-A7D9 assigned folded
//     nowhere; corpus 0x, split unchanged.
//  2. Installer: underscored non-final (folder)
//     segment allowed while every payload folder
//     is underscore-free; earlier dotted-folder,
//     segment-cap/depth/repeat and trailing-dot/
//     space, ADS-colon, reserved and non-ASCII
//     guards stay pinned.
//  3. Collector Sentry sntryu_, Shopify shppa_/
//     shpss_/shpca_, FCM AAAA...:APA91b and
//     Teams incoming-webhook shapes (prose/short
//     slugs pass, corpus 0 false positives).
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, masked API key with eye toggle,
//     fa/en 410 keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

internal static class BughuntUi2337d26Tests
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
        check(root != null, "ui2337d26: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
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

        // 1. Stroke/glottal/double-thorn folds.
        check(TrainingModes.Normalize(
                  "\uA7B8\uA7B9\uA7BA\uA7BB" +
                  "\uA7BC\uA7BD\uA7BE\uA7BF") ==
                  "uuaaiiuu" &&
              TrainingModes.Normalize(
                  "\uA7C0\uA7C1\uA7C2\uA7C3" +
                  "\uA7C4\uA7C5\uA7C6\uA7C7") ==
                  "oowwcszd" &&
              TrainingModes.Normalize(
                  "\uA7C8\uA7C9\uA7CA\uA7D0" +
                  "\uA7D1\uA7D6\uA7D7\uA7D8" +
                  "\uA7D9") ==
                  "dssggssss" &&
              TrainingModes.Normalize(
                  "\uA7D3\uA7D5") == "ththww" &&
              Toks("\uA7B9\uA7C8\uA7D3") == "udthth" &&
              // Acronym boundary parity with plain
              // "UCthth": capitals split u|cthth.
              Toks("\uA7B8\uA7C4\uA7D3") == "u|cthth" &&
              Toks("a\uA7D5b") == "awwb",
            "ui2337d26: stroke/glottal/double-thorn folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui2337d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer underscored-folder refusal;
        // earlier dotted-folder, segment-cap/depth/
        // repeat, trailing-dot/space, ADS-colon,
        // reserved and non-ASCII guards stay pinned.
        check(iss.Contains(
                  "Underscored folder segment") &&
              iss.Contains("(ui2337d26)") &&
              iss.Contains(
                  "(Pos('_', Seg) > 0)") &&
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
            "ui2337d26: installer underscored folder, guards kept");
        // 3. Collector token shapes (behaviour
        // probed in python red/green; pins keep).
        check(ingest.Contains("sntryu_") &&
              ingest.Contains("shp(?:pa|ss|ca)_") &&
              ingest.Contains("APA91b") &&
              ingest.Contains("webhookb2") &&
              ingest.Contains("standard_"),
            "ui2337d26: collector sentry/shopify/fcm/teams shapes");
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
            "ui2337d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui2337d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui2337d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui2337d26 pin: masked API key with eye toggle");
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
            "ui2337d26 pin: fa/en 410 keys, placeholder parity");
    }
}
