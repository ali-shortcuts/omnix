// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 06:37 Kabul (base f47f4c0 ui0607d27):
//  1. Squared letters U+1F19B-1F1AC fold
//     decision (backlog): 18 So glyphs survive
//     FormKC; Tokenize/collector dropped them
//     whole. 17 fold to their text (3D/2K/4K/8K/
//     5.1/7.1/22.2/60P/120P/d/HC/HDR/HI-RES/
//     LOSSLESS/SHV/UHD/VOD); U+1F19C second
//     screen has no letter spelling and stays
//     a symbol. Corpus 0x, split unchanged.
//  2. Installer OMNIX* wrong-subfolder
//     (backlog): PayloadNameAllowed allowed an
//     OMNIX* payload-extension name in ANY
//     subfolder shape the folder checks let
//     through (runtimes\<file>,
//     runtimes\win-x64\<file>,
//     fa-IR\win-x64\<file>), aiming the sweep
//     at a user file in a wrong subfolder; the
//     only OMNIX* subfolder payload shapes are
//     fa-IR\<file> (satellite) and
//     runtimes\win-x64\native\<file> (native),
//     plus root. Package guard mirrors it.
//     Earlier guards pinned.
//  3. Collector Backblaze K00 application-key
//     shape (31 chars slipped the generic gate;
//     short K00 slugs pass, corpus 0 false
//     positives); SettingsInput length-gated
//     prefix parity (recorded verbatim before).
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

internal static class BughuntUi0637d27Tests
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
        check(root != null, "ui0637d27: repo root found");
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

        // 1. Squared letters U+1F19B-1F1AC fold
        // decision: 17 fold to text, U+1F19C
        // second-screen stays a symbol (no
        // letter spelling); corpus 0x.
        check(TrainingModes.Normalize(
                  "\U0001F19B\U0001F19D\U0001F19E\U0001F19F") ==
                  "3d2k4k8k" &&
              TrainingModes.Normalize(
                  "\U0001F1A0\U0001F1A1\U0001F1A2") ==
                  "5.17.122.2" &&
              TrainingModes.Normalize(
                  "\U0001F1A3\U0001F1A4\U0001F1A5") ==
                  "60p120pd" &&
              TrainingModes.Normalize(
                  "\U0001F1A6\U0001F1A7\U0001F1A9") ==
                  "hchdrlossless" &&
              TrainingModes.Normalize(
                  "\U0001F1AA\U0001F1AB\U0001F1AC") ==
                  "shvuhdvod" &&
              TrainingModes.Normalize(
                  "\U0001F1A8") == "hi-res" &&
              TrainingModes.Normalize(
                  "a\U0001F19Cb") == "a\U0001F19Cb" &&
              Toks("a\U0001F19Cb") == "a|b" &&
              Toks("x\U0001F19By") == "x|3|dy" &&
              ingest.Contains("0x1f19b") &&
              ingest.Contains("0x1f1ac") &&
              !ingest.Contains("0x1f19c"),
            "ui0637d27: squared letters fold, 1f19c symbol");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0637d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer OMNIX* wrong-subfolder:
        // only root, fa-IR\<file> and
        // runtimes\win-x64\native\<file> are
        // sweep targets; package guard mirrors.
        string pkg = Read(root, "build", "package.ps1");
        check(iss.Contains(
                  "OMNIX subfolder shape segment") &&
              iss.Contains("(ui0637d27)") &&
              iss.Contains("'fa-ir\\'") &&
              iss.Contains(
                  "'runtimes\\win-x64\\native\\'") &&
              pkg.Contains("ui0637d27") &&
              pkg.Contains("fa-IR") &&
              pkg.Contains("runtimes\\win-x64\\native") &&
              iss.Contains(
                  "Known payload name root segment") &&
              iss.Contains(
                  "Final-file OMNIX stem segment") &&
              iss.Contains(
                  "Exact hyphen folder name segment") &&
              iss.Contains("Seg <> 'fa-IR'") &&
              iss.Contains("Seg <> 'win-x64'") &&
              iss.Contains(
                  "Exact plain folder name segment") &&
              iss.Contains("Seg <> 'runtimes'") &&
              iss.Contains("Seg <> 'native'") &&
              iss.Contains("Length(Seg) > 64") &&
              iss.Contains("SegCount > 4") &&
              iss.Contains("Pos(':', Rel) > 0") &&
              iss.Contains(
                  "SegmentIsReservedDevice(Seg)"),
            "ui0637d27: installer OMNIX subfolder shape, guards kept");
        // 3. Collector Backblaze K00 shape
        // (slipped generic gate at 31 chars;
        // short K00 slugs pass, corpus 0 FP)
        // + SettingsInput length-gated parity.
        check(ingest.Contains("K00[A-Za-z0-9+/]") &&
              settingsInput.Contains("\"k00\"") &&
              SettingsInput.SafeMonitorToken(
                  "K003" +
                  "aB3dE6gH9jK2mN5pQ8sT1vW4xY7") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "K00-model") == "K00-model",
            "ui0637d27: collector backblaze K00 shape");
        // 8. UI exact-rule pins + fa/en parity.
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
            "ui0637d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0637d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0637d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0637d27 pin: masked API key with eye toggle");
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
            "ui0637d27 pin: fa/en 412 keys, placeholder parity");
    }
}
