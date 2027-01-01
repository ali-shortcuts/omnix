using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 16:37 Kabul (base 7699ae3 ui1537d26):
//  1. Trainer/collector hook/horn/bar/open Latin
//     folds: b/c/d/g/k/l/n/p/t/v/y/z hook, i/o
//     stroke-bar, o/u horn, open o/e, schwa and
//     wynn fold to the plain letter and oi/esh/
//     ezh expand to oi/sh/zh like ae/oe/th; the
//     variant spelling routed/graded/deduped
//     apart. Corpus 0x, split unchanged.
//  2. Installer (backlog): trailing-punctuation
//     segment ('dir#', 'OMNIX.Core.dll~', 'foo_')
//     allowed while leading punctuation and
//     trailing dot/space were refused; every
//     payload segment ends alphanumeric.
//  3. Collector taught text: WooCommerce
//     ck_/cs_ hex40, AWS session FQoGZXIvYXdz,
//     Scaleway SCWSECRET- and YouTrack perm:
//     shapes stored verbatim; ck_report/cs_101
//     slugs and pk_live_/sb_publishable_ public
//     pass, corpus 0 false positives.
//  4. Collector source: generic *_pin/*_pwd/
//     *_pass/*_private params (value-gated,
//     short/docs values pass) and check/scan/
//     parse/audit/debug token paths stored
//     verbatim; docs slugs and status/sort pass.
//  5. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 412 keys, placeholder parity.
internal static class BughuntUi1637d26Tests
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
        check(root != null, "ui1637d26: repo root found");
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

        // 1. Hook/horn/bar/open Latin folds.
        check(TrainingModes.Normalize(
                  "\u0181eta") == "beta" &&
              TrainingModes.Normalize("\u0253eta") ==
                  "beta" &&
              TrainingModes.Normalize("\u0187at") ==
                  "cat" &&
              TrainingModes.Normalize("\u018aog") ==
                  "dog" &&
              TrainingModes.Normalize("\u0193o") ==
                  "go" &&
              TrainingModes.Normalize("\u0198ilo") ==
                  "kilo" &&
              TrainingModes.Normalize("\u026cine") ==
                  "line" &&
              TrainingModes.Normalize("\u019dame") ==
                  "name" &&
              TrainingModes.Normalize("\u01a4in") ==
                  "pin" &&
              TrainingModes.Normalize("\u01abest") ==
                  "test" &&
              TrainingModes.Normalize("\u01b2an") ==
                  "van" &&
              TrainingModes.Normalize("\u01b3es") ==
                  "yes" &&
              TrainingModes.Normalize("\u01b5oo") ==
                  "zoo" &&
              TrainingModes.Normalize("\u0197n") ==
                  "in" &&
              TrainingModes.Normalize("\u0186pen") ==
                  "open" &&
              TrainingModes.Normalize("\u01a0n") ==
                  "on" &&
              TrainingModes.Normalize("\u01a2l") ==
                  "oil" &&
              TrainingModes.Normalize("\u01afp") ==
                  "up" &&
              TrainingModes.Normalize("\u0190gg") ==
                  "egg" &&
              TrainingModes.Normalize("\u018fgg") ==
                  "egg" &&
              TrainingModes.Normalize("\u01a9ip") ==
                  "ship" &&
              TrainingModes.Normalize("\u01b7oo") ==
                  "zhoo" &&
              TrainingModes.Normalize("\u01bfin") ==
                  "win" &&
              Toks("\u0181eta") == "beta" &&
              Toks("\u01a9IP") == "ship" &&
              Toks("\u01a2l") == "oil",
            "ui1637d26: hook/horn/bar/open latin folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui1637d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer trailing-punctuation segment.
        check(iss.Contains(
                "Trailing-punctuation segment (ui1637d26,"),
            "ui1637d26: installer trailing-punctuation segment refused");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("c[ks]_[0-9a-f]{40}") &&
              ingest.Contains("FQoGZXIvYXdz") &&
              ingest.Contains("SCWSECRET-") &&
              ingest.Contains("perm:[A-Za-z0-9._=-]"),
            "ui1637d26: collector woocommerce/aws-session/scaleway/youtrack");
        check(ingest.Contains("'_pin', '_pwd', '_pass'") &&
              ingest.Contains("check|scan|parse|audit|debug"),
            "ui1637d26: collector generic pin/pwd/pass/private params + token paths");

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
            "ui1637d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1637d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1637d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui1637d26 pin: fa/en 412 keys, placeholder parity");
    }
}
