// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 00:07 Kabul (base 4f17c70 ui2337d26):
//  1. Trainer/collector modifier/reversed-half-h/
//     sideways-i/epigraphic Latin U+A7F2-A7FF
//     assigned folded nowhere (FormKC only
//     reached F2-F4/F8/F9); corpus 0x, split
//     unchanged.
//  2. Installer: multi-hyphen non-final (folder)
//     segment allowed while every payload folder
//     carries at most one hyphen (fa-IR/win-x64);
//     earlier dotted/underscored-folder, segment-
//     cap/depth/repeat and trailing-dot/space,
//     ADS-colon, reserved and non-ASCII guards
//     stay pinned.
//  3. Collector Amazon amzn.mws/oa2-cs/Atza|,
//     Dynatrace dt0.., Cloudflare-Origin v1.0-,
//     Doppler dp.*, Vault hv[sbr]., FlyV1 and
//     LaunchDarkly sdk/api/mob-uuid shapes
//     (prose/short slugs pass, corpus 0 false
//     positives); SettingsInput parity prefixes.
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
using OMNIX.Core.Ui;

internal static class BughuntUi0007d27Tests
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
        check(root != null, "ui0007d27: repo root found");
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

        // 1. Modifier/epigraphic folds U+A7F2-A7FF.
        check(TrainingModes.Normalize(
                  "\uA7F2\uA7F3\uA7F4\uA7F5" +
                  "\uA7F6\uA7F7\uA7F8\uA7F9") ==
                  "cfqhhihoe" &&
              TrainingModes.Normalize(
                  "\uA7FA\uA7FB\uA7FC\uA7FD" +
                  "\uA7FE\uA7FF") == "mfpmim" &&
              Toks("a\uA7F9b") == "aoeb" &&
              Toks("\uA7F6\uA7FE") == "hi" &&
              Toks("\uA7FA\uA7FF") == "mm",
            "ui0007d27: modifier/epigraphic folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0007d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer multi-hyphen folder refusal;
        // earlier dotted/underscored-folder, segment-
        // cap/depth/repeat, trailing-dot/space,
        // ADS-colon, reserved and non-ASCII guards
        // stay pinned.
        check(iss.Contains(
                  "Multi-hyphen folder segment") &&
              iss.Contains("(ui0007d27)") &&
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
            "ui0007d27: installer multi-hyphen folder, guards kept");
        // 3. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("amzn") &&
              ingest.Contains("Atz[ar]") &&
              ingest.Contains("dt0[a-z]") &&
              ingest.Contains("dp\\.(?:st|ct|pt|scim|audit)") &&
              ingest.Contains("hv[sbr]") &&
              ingest.Contains("FlyV1") &&
              ingest.Contains("(?:sdk|api|mob)-") &&
              settingsInput.Contains("\"dp.ct.\"") &&
              settingsInput.Contains("\"hvr.\"") &&
              settingsInput.Contains("\"amzn.\"") &&
              settingsInput.Contains("\"dt0c01.\"") &&
              SettingsInput.SafeMonitorToken(
                  "dp.ct.abcdefghijklmnop") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "hvr.abcdefghijklmnop") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "amzn.mws.01234567-89ab-cdef-" +
                  "0123-456789abcdef") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini",
            "ui0007d27: collector amazon/dynatrace/doppler/vault shapes");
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
            "ui0007d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0007d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0007d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0007d27 pin: masked API key with eye toggle");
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
            "ui0007d27 pin: fa/en 410 keys, placeholder parity");
    }
}
