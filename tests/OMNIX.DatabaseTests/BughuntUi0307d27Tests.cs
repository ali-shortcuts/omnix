// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 03:07 Kabul (base af256b9 ui0237d27):
//  1. Astral numeral glyphs (backlog):
//     Cuneiform U+12400-1246E, Coptic Epact
//     U+102E1-102FB, Old Italic/Gothic/Old
//     Persian U+10320-10323/U+10341/U+1034A/
//     U+103D1-103D5, Kaktovik/Mayan
//     U+1D2C0-1D2D3/U+1D2E0-1D2F3 and Mende
//     U+1E8C7-1E8CF (No/Nl) survive FormKC,
//     so Tokenize/collector dropped them and
//     SettingsInput reset the limit; corpus
//     0x, split unchanged. Cuneiform
//     punctuation U+12470-12474 stays symbol.
//  2. Installer: plain (hyphenless) folder
//     segment of length 5 or 7 ('abcde',
//     'abcdefg') passed; payload plain
//     folders are native(6)/runtimes(8) and
//     the 5/7 lengths are fa-IR/win-x64
//     hyphen shapes only. Earlier guards
//     stay pinned.
//  3. Collector NVIDIA nvapi-, Vercel vcp_
//     and Cloudflare cfk_/cfoat_ token shapes
//     (all slipped the generic gate at
//     probed lengths, prose/short slugs
//     pass, corpus 0 false positives;
//     SendGrid SG. already caught
//     generically, pinned in SettingsInput);
//     SettingsInput parity prefixes nvapi-/
//     cfk_/cfoat_ (vcp_/sg. already present).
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

internal static class BughuntUi0307d27Tests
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
        check(root != null, "ui0307d27: repo root found");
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

        // 1. Cuneiform/Coptic/early-astral folds.
        check(TrainingModes.Normalize(
                  "\U00012400\U00012415\U00012432" +
                  "\U00012455\U0001245A\U00012469") ==
                  "2121600051\u204434" &&
              TrainingModes.Normalize(
                  "\U000102E1\U000102E9\U000102EA" +
                  "\U000102F3\U000102FB") ==
                  "1910100900" &&
              TrainingModes.Normalize(
                  "\U00010320\U00010323\U00010341" +
                  "\U0001034A\U000103D5") ==
                  "15090900100" &&
              Toks("a\U00012400b") == "a|2|b" &&
              SettingsInput.ParseHistoryLimit(
                  "\U000102F3", 500, 10, 5000) == 100 &&
              SettingsInput.ParseHistoryLimit(
                  "\U00012468", 500, 10, 5000) == 50 &&
              TrainingModes.Normalize("\U00012470") ==
                  "\U00012470",
            "ui0307d27: cuneiform/coptic/old-italic/gothic/old-persian folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0307d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Kaktovik/Mayan/Mende folds.
        check(TrainingModes.Normalize(
                  "\U0001D2C0\U0001D2C9\U0001D2D3") ==
                  "0919" &&
              TrainingModes.Normalize(
                  "\U0001D2E0\U0001D2E9\U0001D2F3") ==
                  "0919" &&
              TrainingModes.Normalize(
                  "\U0001E8C7\U0001E8CF") == "19" &&
              Toks("\U0001D2D3") == "19" &&
              SettingsInput.ParseHistoryLimit(
                  "\U0001D2D3", 500, 10, 5000) == 19,
            "ui0307d27: kaktovik/mayan/mende folds");

        // 3. Installer plain-folder-length
        // refusal; earlier guards pinned.
        check(iss.Contains(
                  "Plain folder length segment") &&
              iss.Contains(
                  "Mixed-case/win-tail folder segment") &&
              iss.Contains("(ui0307d27)") &&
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
            "ui0307d27: installer plain-folder length, guards kept");
        // 4. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("nvapi-") &&
              ingest.Contains("vcp_") &&
              ingest.Contains("cf(?:k|oat)_") &&
              settingsInput.Contains("\"nvapi-\"") &&
              settingsInput.Contains("\"cfk_\"") &&
              settingsInput.Contains("\"cfoat_\"") &&
              settingsInput.Contains("\"vcp_\"") &&
              settingsInput.Contains("\"sg.\"") &&
              SettingsInput.SafeMonitorToken(
                  "nvapi" + "-aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "cfk_aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "cfoat_aB3dE6gH9jK2mN5pQ8sT1v") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "vcp_aB3dE6gH9jK2mN5pQ8sT1v") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "nvapi-model") == "nvapi-model",
            "ui0307d27: collector nvidia/vercel/cloudflare-global/wrangler shapes");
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
            "ui0307d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0307d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0307d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0307d27 pin: masked API key with eye toggle");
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
            "ui0307d27 pin: fa/en 410 keys, placeholder parity");
    }
}
