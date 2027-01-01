// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 02:37 Kabul (base ba8a362 ui0207d27):
//  1. Astral numeral glyphs (backlog): Aegean
//     U+10107-10133, Greek acrophonic/half/zero
//     U+10140-10178/U+1018A-1018B and counting-
//     rod/tally U+1D360-1D378 (No/Nl) survive
//     FormKC, so Tokenize/collector dropped
//     them and SettingsInput reset the limit;
//     corpus 0x, split unchanged. Aegean
//     weight/measure and Greek unit signs (So)
//     stay symbols.
//  2. Latin Extended-F modifier letters
//     U+10780-107BA and Extended-G U+1DF00-
//     1DF2A assigned (backlog): FormKC reached
//     only part of F (some to G glyphs) and
//     none of G, so they graded/keyed apart
//     and Tokenize dropped the pair whole;
//     corpus 0x. Click/glottal letters stay
//     symbols like the Sk tacks.
//  3. Installer: mixed-case fa-IR tail
//     ('ab-cD'/'ab-Cd') and non-win-x64 tail
//     ('abc-def'/'win-x6y') folder
//     segments passed the digit/hyphen guard;
//     earlier uppercase/long/multi-hyphen/
//     dotted/underscored-folder, segment-cap/
//     depth/repeat, trailing-dot/space,
//     ADS-colon, reserved and non-ASCII guards
//     stay pinned.
//  4. Collector Builder bpk-, Airtable
//     pat<14>.<...>, ClickUp pk_, Contentstack
//     blt and Cloudflare cfut_/cfat_ token
//     shapes (all slipped the generic gate at
//     probed lengths, prose/short slugs pass,
//     corpus 0 false positives); SettingsInput
//     parity prefixes (blt/pk_/pat length-gated,
//     cfut_/cfat_ already present).
//  5. UI exact-rule pins (Ali): top row Chat|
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

internal static class BughuntUi0237d27Tests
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
        check(root != null, "ui0237d27: repo root found");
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

        // 1. Aegean/Greek/counting-rod folds.
        check(TrainingModes.Normalize(
                  "\U00010107\U00010110\U00010119" +
                  "\U00010122\U0001012B\U00010133") ==
                  "11010010001000090000" &&
              TrainingModes.Normalize(
                  "\U00010140\U00010143\U00010147" +
                  "\U00010175\U00010177\U0001018A") ==
                  "1\u204445500001\u204422\u204430" &&
              TrainingModes.Normalize(
                  "\U0001D360\U0001D368\U0001D369" +
                  "\U0001D371\U0001D376\U0001D378") ==
                  "19109055" &&
              Toks("a\U00010107b") == "a|1|b" &&
              SettingsInput.ParseHistoryLimit(
                  "\U00010119", 500, 10, 5000) == 100 &&
              SettingsInput.ParseHistoryLimit(
                  "\U0001D36D", 500, 10, 5000) == 50 &&
              TrainingModes.Normalize("\U0001017A") ==
                  "\U0001017A",
            "ui0237d27: aegean/greek/counting-rod folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0237d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Latin Extended-F/G folds.
        check(TrainingModes.Normalize(
                  "\U00010780\U00010783\U00010787" +
                  "\U00010790\U0001079C\U000107A3" +
                  "\U000107AC\U000107BA") ==
                  "aaaedzfnloetss" &&
              TrainingModes.Normalize(
                  "\U0001DF00\U0001DF03\U0001DF0B" +
                  "\U0001DF12\U0001DF1E\U0001DF25") ==
                  "fnkshdzhsd" &&
              Toks("\U0001DF0B") == "sh" &&
              TrainingModes.Normalize("\U000107B5") ==
                  "\u0298",
            "ui0237d27: latin extended-f/g folds");

        // 3. Installer mixed-case/win-tail folder
        // refusal; earlier guards pinned.
        check(iss.Contains(
                  "Mixed-case/win-tail folder segment") &&
              iss.Contains("(ui0237d27)") &&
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
            "ui0237d27: installer mixed-case/win-tail folder, guards kept");
        // 4. Collector token shapes (behaviour
        // probed in python red/green; pins keep)
        // + SettingsInput prefix parity.
        check(ingest.Contains("bpk-") &&
              ingest.Contains("pat[A-Za-z0-9]{14}") &&
              ingest.Contains("pk_[0-9]") &&
              ingest.Contains("blt[A-Za-z0-9]") &&
              ingest.Contains("cf(?:ut|at)_") &&
              settingsInput.Contains("\"bpk-\"") &&
              settingsInput.Contains("\"cfut_\"") &&
              settingsInput.Contains("\"cfat_\"") &&
              SettingsInput.SafeMonitorToken(
                  "bpk-aB3dE6gH9jK2mN5pQ8sT1vW4xY7zA0") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "cfut_aB3dE6gH9jK2mN5pQ8sT1v") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "bltaB3dE6gH9jK2mN5pQ8sT1v") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "pk_12345678ABCDEFGHIJKLMNOPQRSTUVWXYZ12") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "patAb3dE6gH9jK2mN." +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4xY7z") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "pk_model") == "pk_model" &&
              SettingsInput.SafeMonitorToken(
                  "blt-model") == "blt-model",
            "ui0237d27: collector builder/airtable/clickup/contentstack/cloudflare shapes");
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
            "ui0237d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0237d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0237d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0237d27 pin: masked API key with eye toggle");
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
            "ui0237d27 pin: fa/en 412 keys, placeholder parity");
    }
}
