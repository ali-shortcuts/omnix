using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 17:37 Kabul (base 1fac8a5 ui1707d26):
//  1. Backlog *_hash judged again: generic
//     *_hash params stay unadded (public
//     file/commit checksums are teaching
//     values), but password-hash FORMATS
//     (bcrypt/argon2/crypt) are credential
//     material by format and are now gated
//     wherever they sit; hex checksums pass.
//     Turbopuffer tpuf_/Browserbase bb_live_/
//     Daytona dtn_/Scrapfly scp-live- shapes
//     stored verbatim (slugs pass, corpus 0
//     false positives; Roblox cookie already
//     rejected, shape pinned explicitly).
//  2. Trainer/collector remaining IPA and
//     Latin-Ext-B folds (c-curl, gamma,
//     rams-horn/closed-omega, turned-h and
//     fishhook, l-tilde/bar/lambda-stroke,
//     phi, q-hook, iota); corpus 0x, split
//     unchanged.
//  3. Installer: adjacent-separator segment
//     ('foo--bar', 'foo__bar', 'foo  bar',
//     'foo-.dll', 'foo .-bar') allowed while
//     single interior separators are payload.
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 428 keys, placeholder parity.
internal static class BughuntUi1737d26Tests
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
        check(root != null, "ui1737d26: repo root found");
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

        // 1. Remaining IPA/Latin-Ext-B Latin folds.
        check(TrainingModes.Normalize("\u0255at") == "cat" &&
              TrainingModes.Normalize("\u0263o") == "go" &&
              TrainingModes.Normalize("\u0194o") == "go" &&
              TrainingModes.Normalize("\u0264pen") == "open" &&
              TrainingModes.Normalize("\u0277pen") == "open" &&
              TrainingModes.Normalize("\u0265at") == "hat" &&
              TrainingModes.Normalize("\u02aeat") == "hat" &&
              TrainingModes.Normalize("\u02afat") == "hat" &&
              TrainingModes.Normalize("\u026bine") == "line" &&
              TrainingModes.Normalize("\u019aine") == "line" &&
              TrainingModes.Normalize("\u019bine") == "line" &&
              TrainingModes.Normalize("\u0278ile") == "file" &&
              TrainingModes.Normalize("\u02a0ueue") == "queue" &&
              TrainingModes.Normalize("\u0196n") == "in" &&
              Toks("\u0265at") == "hat" &&
              Toks("\u0255at") == "cat",
            "ui1737d26: remaining IPA/latin-ext-b folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui1737d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer adjacent-separator segment.
        check(iss.Contains(
                "Adjacent-separator segment (ui1737d26)") &&
              iss.Contains("Pos('--', Seg)") &&
              iss.Contains("Pos('__', Seg)") &&
              iss.Contains("Pos('  ', Seg)") &&
              iss.Contains("Pos('-.', Seg)") &&
              iss.Contains("Pos('._', Seg)"),
            "ui1737d26: installer adjacent-separator segment refused");

        // 3. Collector token shapes + password-hash
        // formats (behaviour probed in python
        // red/green; pins keep shapes).
        check(ingest.Contains("tpuf_[A-Za-z0-9_-]{16,}") &&
              ingest.Contains("bb_live_[A-Za-z0-9_-]{16,}") &&
              ingest.Contains("dtn_[A-Za-z0-9_-]{16,}") &&
              ingest.Contains("scp-live-[A-Za-z0-9_-]{16,}") &&
              ingest.Contains("WARNING:-DO-NOT-SHARE-THIS"),
            "ui1737d26: collector turbopuffer/browserbase/daytona/scrapfly shapes");
        check(ingest.Contains("$2[aby]") &&
              ingest.Contains("$argon2(?:id|i|d)") &&
              ingest.Contains("$[1567]"),
            "ui1737d26: collector password-hash formats gated, generic hash unadded");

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
            "ui1737d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1737d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1737d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui1737d26 pin: fa/en 428 keys, placeholder parity");
    }
}
