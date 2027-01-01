// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 02:07 Kabul (base 32a39b5 ui0137d27):
//  1. Trainer/collector numeral glyphs that
//     survive FormKC: archaic Roman U+2180-
//     2182/U+2185-2188 (Nl), negative/double
//     circled U+24EB-24FF and black-square
//     circled tens U+3248-324F (No) folded
//     nowhere, so Tokenize/collector dropped
//     them and SettingsInput reset the limit;
//     corpus 0x, split unchanged. Astral
//     Aegean/Greek/counting-rod numerals and
//     Latin Extended-F/G remain backlog.
//  2. Installer: digit/hyphen-position folder
//     shapes (backlog): a non-final segment
//     with a digit outside the win-x64 shape
//     ('runtim3s', 'abc123', 'fa-1R') or a
//     hyphen outside fa-IR/win-x64 position
//     ('abcd-ef', 'ab-cdef') was allowed while
//     every payload folder is runtimes/native
//     (letters), fa-IR (hyphen 3 of 5) or
//     win-x64 (hyphen 4 of 7, digits last two);
//     earlier uppercase/long/multi-hyphen/
//     dotted/underscored-folder, segment-cap/
//     depth/repeat, trailing-dot/space,
//     ADS-colon, reserved and non-ASCII guards
//     stay pinned.
//  3. Collector Ory ory_pat_, Cal.com
//     cal_live/test_, Covalent cqt_, QuickNode
//     QN_ and Teamwork twp_ token shapes (all
//     slipped the generic gate; Sonar squ_/
//     sqa_/sqp_ and Asana 1/...: already caught
//     generically, prose/short slugs pass,
//     corpus 0 false positives); SettingsInput
//     parity prefixes (QN_ length-gated).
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

internal static class BughuntUi0207d27Tests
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
        check(root != null, "ui0207d27: repo root found");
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

        // 1. Archaic Roman + negative/double
        // circled + black-square numeral folds.
        check(TrainingModes.Normalize(
                  "\u2180\u2181\u2182\u2185" +
                  "\u2186\u2187\u2188") ==
                  "100050001000065050000100000" &&
              TrainingModes.Normalize(
                  "\u24EB\u24EC\u24ED\u24EE\u24EF" +
                  "\u24F0\u24F1\u24F2\u24F3\u24F4") ==
                  "11121314151617181920" &&
              TrainingModes.Normalize(
                  "\u24F5\u24F6\u24F7\u24F8\u24F9" +
                  "\u24FA\u24FB\u24FC\u24FD\u24FE" +
                  "\u24FF") == "123456789100" &&
              TrainingModes.Normalize(
                  "\u3248\u3249\u324A\u324B" +
                  "\u324C\u324D\u324E\u324F") ==
                  "1020304050607080" &&
              Toks("a\u2185b") == "a|6|b" &&
              Toks("\u24EB") == "11" &&
              SettingsInput.ParseHistoryLimit(
                  "\u2180", 500, 10, 5000) == 1000 &&
              SettingsInput.ParseHistoryLimit(
                  "\u324C", 500, 10, 5000) == 50,
            "ui0207d27: roman/circled numeral-glyph folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0207d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer digit/hyphen-position
        // folder refusal; earlier uppercase/long/
        // multi-hyphen/dotted/underscored-folder,
        // segment-cap/depth/repeat, trailing-dot/
        // space, ADS-colon, reserved and
        // non-ASCII guards pinned.
        check(iss.Contains(
                  "Digit/hyphen-position folder segment") &&
              iss.Contains("(ui0207d27)") &&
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
            "ui0207d27: installer digit/hyphen folder, guards kept");
        // 3. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("ory_pat_") &&
              ingest.Contains("cal_(?:live|test)_") &&
              ingest.Contains("cqt_") &&
              ingest.Contains("QN_") &&
              ingest.Contains("twp_") &&
              settingsInput.Contains("\"ory_pat_\"") &&
              settingsInput.Contains("\"cal_live_\"") &&
              settingsInput.Contains("\"cal_test_\"") &&
              settingsInput.Contains("\"cqt_\"") &&
              settingsInput.Contains("\"twp_\"") &&
              SettingsInput.SafeMonitorToken(
                  "ory_pat_aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "cal_live_aB3dE6gH9jK2mN5pQ8sT1vW4x") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "cal_test_aB3dE6gH9jK2mN5pQ8sT1vW4x") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "cqt_aB3dE6gH9jK2mN5pQ8sT1vW4") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "QN_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "twp_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "qn-model") == "qn-model",
            "ui0207d27: collector ory/cal/covalent/quicknode/teamwork shapes");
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
            "ui0207d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0207d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0207d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0207d27 pin: masked API key with eye toggle");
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
            "ui0207d27 pin: fa/en 412 keys, placeholder parity");
    }
}
