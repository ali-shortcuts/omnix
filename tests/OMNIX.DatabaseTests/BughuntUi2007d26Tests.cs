// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 20:07 Kabul (base 8c967f6 ui1937d26):
//  1. Trainer/collector medieval p/q/r/rum/v
//     letters U+A750-A75F folded nowhere;
//     corpus 0x, split unchanged.
//  2. Installer: three-character and interior-
//     space segments allowed while the shortest
//     payload segment is fa-IR and no payload
//     segment carries a space.
//  3. Collector Luma legacy luma- token shape
//     (Dream Machine keys; luma-api- was gated,
//     plain luma- was not; docs slugs pass,
//     corpus 0 false positives).
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 428 keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

internal static class BughuntUi2007d26Tests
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
        check(root != null, "ui2007d26: repo root found");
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

        // 1. Medieval p/q/r/rum/v folds.
        check(TrainingModes.Normalize(
                  "\uA750\uA751\uA752\uA753\uA754\uA755") ==
                  "pppppp" &&
              TrainingModes.Normalize(
                  "\uA756\uA757\uA758\uA759") == "qqqq" &&
              TrainingModes.Normalize("\uA75A\uA75B") == "rr" &&
              TrainingModes.Normalize("\uA75C\uA75D") ==
                  "rumrum" &&
              TrainingModes.Normalize("\uA75E\uA75F") == "vv" &&
              Toks("\uA751\uA75D\uA75F") == "prumv" &&
              Toks("\uA757") == "q",
            "ui2007d26: medieval p/q/r/rum/v folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui2007d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer 3-char / space segment.
        check(iss.Contains("Three-character segment") &&
              iss.Contains("(ui2007d26)") &&
              iss.Contains("if Length(Seg) = 3 then exit;") &&
              iss.Contains("Interior-space segment") &&
              iss.Contains("if Pos(' ', Seg) > 0 then exit;"),
            "ui2007d26: installer 3-char/space refused");

        // 3. Collector token shapes (behaviour
        // probed in python red/green; pins keep).
        check(ingest.Contains("luma-(?!api-)") &&
              ingest.Contains("luma-api-"),
            "ui2007d26: collector luma legacy shape");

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
            "ui2007d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui2007d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui2007d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui2007d26 pin: fa/en 428 keys, placeholder parity");
    }
}
