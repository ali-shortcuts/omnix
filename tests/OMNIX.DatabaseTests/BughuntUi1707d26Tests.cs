using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 17:07 Kabul (base 6a873a3 ui1637d26):
//  1. Backlog Courier pk_prod_ conflict: pk_ is a
//     server secret for Courier but a public
//     publishable key elsewhere, so pk_(prod|test)_
//     is context-gated (courier/hgraph within 40
//     chars) and bare pk_prod_/pk_live_ public
//     passes; dk_(prod|test)_ draft keys gated
//     bare. Sanity sk+60 alnum (no dash) and
//     Datadog/Bugsnag context hex32/40 (bare
//     MD5/SHA1 checksums pass) stored verbatim.
//     Generic *_salt params/assignments join the
//     value-gated class; *_hash NOT added (public
//     checksums, not provably safe).
//  2. Trainer/collector turned/reversed/small-
//     capital/topbar IPA Latin folds (alpha,
//     b/d topbar, reversed e, turned r/t/v/w/y,
//     retroflex/curl/hook, dz/ts/tsh/hv/oe/sh/zh
//     ligatures); corpus 0x, split unchanged.
//  3. Installer: interior metacharacter segment
//     ('foo&bar', "foo'bar") allowed while leading
//     and trailing punctuation were refused.
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 410 keys, placeholder parity.
internal static class BughuntUi1707d26Tests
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
        check(root != null, "ui1707d26: repo root found");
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

        // 1. Turned/small-capital/topbar Latin folds.
        check(TrainingModes.Normalize("\u0251lpha") == "alpha" &&
              TrainingModes.Normalize("\u0250bout") == "about" &&
              TrainingModes.Normalize("\u0182eta") == "beta" &&
              TrainingModes.Normalize("\u0299eta") == "beta" &&
              TrainingModes.Normalize("\u0189og") == "dog" &&
              TrainingModes.Normalize("\u018cog") == "dog" &&
              TrainingModes.Normalize("\u018egg") == "egg" &&
              TrainingModes.Normalize("\u025cgg") == "egg" &&
              TrainingModes.Normalize("\u0262o") == "go" &&
              TrainingModes.Normalize("\u0266at") == "hat" &&
              TrainingModes.Normalize("\u026an") == "in" &&
              TrainingModes.Normalize("\u0249ump") == "jump" &&
              TrainingModes.Normalize("\u029eilo") == "kilo" &&
              TrainingModes.Normalize("\u029fine") == "line" &&
              TrainingModes.Normalize("\u019cama") == "mama" &&
              TrainingModes.Normalize("\u0274ame") == "name" &&
              TrainingModes.Normalize("\u0279un") == "run" &&
              TrainingModes.Normalize("\u0282un") == "sun" &&
              TrainingModes.Normalize("\u0287est") == "test" &&
              TrainingModes.Normalize("\u028ap") == "up" &&
              TrainingModes.Normalize("\u028can") == "van" &&
              TrainingModes.Normalize("\u028din") == "win" &&
              TrainingModes.Normalize("\u028ees") == "yes" &&
              TrainingModes.Normalize("\u0290oo") == "zoo" &&
              TrainingModes.Normalize("\u0276l") == "oel" &&
              TrainingModes.Normalize("\u0195") == "hv" &&
              TrainingModes.Normalize("\u02a3ump") == "dzump" &&
              TrainingModes.Normalize("\u02a6at") == "tsat" &&
              TrainingModes.Normalize("\u01aaoo") == "shoo" &&
              TrainingModes.Normalize("\u01b8oo") == "zhoo" &&
              Toks("\u0251lpha") == "alpha" &&
              Toks("\u02a7at") == "tshat" &&
              Toks("\u0279un") == "run",
            "ui1707d26: turned/small-capital/topbar latin folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui1707d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer interior-metacharacter segment.
        check(iss.Contains(
                "Interior metacharacter segment (ui1707d26)"),
            "ui1707d26: installer interior-metacharacter segment refused");

        // 3. Collector backlog (behaviour probed in
        // python red/green; pins keep shapes).
        check(ingest.Contains("dk_(?:prod|test)_") &&
              ingest.Contains("(?i:courier|hgraph)") &&
              ingest.Contains("sk(?=[A-Za-z0-9]{60,}") &&
              ingest.Contains("(?i:datadog|bugsnag|"),
            "ui1707d26: collector courier/sanity/datadog-bugsnag backlog");
        check(ingest.Contains("'_private', '_salt'") &&
              ingest.Contains("(?:key|seed|pin|otp|csrf|salt)"),
            "ui1707d26: collector generic salt params/assignments");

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
            "ui1707d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1707d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1707d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui1707d26 pin: fa/en 410 keys, placeholder parity");
    }
}
