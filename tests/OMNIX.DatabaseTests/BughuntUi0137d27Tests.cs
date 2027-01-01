// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 01:37 Kabul (base 6b8f5a1 ui0107d27):
//  1. Trainer/collector Latin Extended-E
//     U+AB45-U+AB69 assigned (stirrup/double/
//     script r, baseline esh, ui/uo/oe forms,
//     chi/x, modifier heng/l/u/w, yat, dz/ts
//     digraphs; Sk breve/tacks stay symbols)
//     plus Ethiopic/Tamil/Malayalam numeral
//     glyphs U+1369-137C/U+0BF0-0BF2/U+0D70-
//     0D72 (No, so the Nd fold missed them and
//     Tokenize/collector dropped them; the two
//     combining-digit blocks are already done)
//     folded nowhere; corpus 0x, split unchanged.
//  2. Installer: uppercase non-final (folder)
//     segment outside the fa-IR shape allowed
//     ('Native', 'RUNTIMES', 'win-X64') while
//     every payload folder is lowercase except
//     the fa-IR tail; earlier long/multi-hyphen/
//     dotted/underscored-folder, segment-cap/
//     depth/repeat and trailing-dot/space,
//     ADS-colon, reserved and non-ASCII guards
//     stay pinned. Digit/hyphen-position folder
//     shapes remain backlog.
//  3. Collector Duffel duffel_, EasyPost EZAK/
//     EZTK, Frame.io fio-u-, HubSpot pat-na1-/
//     pat-eu1-, Prefect pnu_, Samsara
//     samsara_api_, Shippo shippo_live/test_
//     and Typeform tfp_ token shapes (all
//     slipped the generic gate; prose/short
//     slugs pass, corpus 0 false positives);
//     SettingsInput parity prefixes.
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, masked API key with eye toggle,
//     fa/en 412 keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

internal static class BughuntUi0137d27Tests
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
        check(root != null, "ui0137d27: repo root found");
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

        // 1. Latin Extended-E folds U+AB45-U+AB69
        // (double-r/esh/ui/oe/uo/dz/ts expand)
        // + Ethiopic/Tamil/Malayalam numerals.
        check(TrainingModes.Normalize(
                  "\uAB45\uAB46\uAB47\uAB48" +
                  "\uAB49\uAB4A\uAB4B\uAB4C") ==
                  "rrrrrrrrrr" &&
              TrainingModes.Normalize(
                  "\uAB4D\uAB4E\uAB4F\uAB50" +
                  "\uAB51\uAB52") == "shuuuiuiu" &&
              TrainingModes.Normalize(
                  "\uAB53\uAB54\uAB55\uAB56" +
                  "\uAB57\uAB58\uAB59\uAB5A" +
                  "\uAB5C\uAB5D\uAB5E\uAB5F") ==
                  "xxxxxxxyhllu" &&
              TrainingModes.Normalize(
                  "\uAB60\uAB61\uAB62\uAB63" +
                  "\uAB64\uAB65\uAB66\uAB67" +
                  "\uAB68\uAB69") == "eeoeuoaodztsrw" &&
              Toks("a\uAB48b") == "arrb" &&
              Toks("a\uAB62b") == "aoeb" &&
              TrainingModes.Normalize(
                  "\u1369\u1372\u137B\u137C") ==
                  "11010010000" &&
              TrainingModes.Normalize(
                  "\u0BF0\u0BF1\u0BF2") == "101001000" &&
              TrainingModes.Normalize(
                  "\u0D70\u0D71\u0D72") == "101001000" &&
              Toks("\u1369\u1372") == "110" &&
              SettingsInput.ParseHistoryLimit(
                  "\u1369\u1372", 500, 10, 5000) == 110 &&
              SettingsInput.ParseHistoryLimit(
                  "\u0BF1", 500, 10, 5000) == 100,
            "ui0137d27: latin-ext-e/numeral-glyph folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0137d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer uppercase-folder refusal;
        // earlier long/multi-hyphen/dotted/
        // underscored-folder, segment-cap/depth/
        // repeat, trailing-dot/space, ADS-colon,
        // reserved and non-ASCII guards pinned.
        check(iss.Contains(
                  "Uppercase folder segment") &&
              iss.Contains("(ui0137d27)") &&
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
            "ui0137d27: installer uppercase folder, guards kept");
        // 3. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("duffel_") &&
              ingest.Contains("EZ[AT]K") &&
              ingest.Contains("fio-u-") &&
              ingest.Contains("pat-") &&
              ingest.Contains("pnu_") &&
              ingest.Contains("samsara_api_") &&
              ingest.Contains("shippo_") &&
              ingest.Contains("tfp_") &&
              settingsInput.Contains("\"duffel_\"") &&
              settingsInput.Contains("\"fio-u-\"") &&
              settingsInput.Contains("\"pnu_\"") &&
              settingsInput.Contains("\"samsara_api_\"") &&
              settingsInput.Contains("\"shippo_\"") &&
              settingsInput.Contains("\"tfp_\"") &&
              SettingsInput.SafeMonitorToken(
                  "duffel_test_aB3dE6gH9jK2mN5p") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "EZAKaB3dE6gH9jK2mN5pQ8sT1vW4xY7zA0bC") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "fio-u-aB3dE6gH9jK2mN5pQ8sT1") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "pat-na1-aB3dE6gH-9jK2-mN5p-Q8sT") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "pnu_aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "samsara_api_aB3dE6gH9jK2mN5p") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "shippo_live_aB3dE6gH9jK2mN5pQ8") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "tfp_aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "duffel-bag") == "duffel-bag",
            "ui0137d27: collector duffel/easypost/frameio/hubspot shapes");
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
            "ui0137d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0137d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0137d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0137d27 pin: masked API key with eye toggle");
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
            "ui0137d27 pin: fa/en 412 keys, placeholder parity");
    }
}
