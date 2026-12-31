using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 15:07 Kabul (base 321e91f ui1437d26):
//  1. Trainer/collector Latin ligature/stroke
//     folds: ae/oe ligatures expand, o/d/l stroke,
//     thorn and eth fold to o/d/l/th/d like the
//     sharp-s/final-sigma/dotted-I siblings; the
//     ligature spelling routed/graded/deduped
//     apart from the expanded spelling. Corpus
//     0x every folded letter, split unchanged.
//     (ij ligature and long s already fold via
//     FormKC/NFKC, pinned.)
//  2. Installer: leading apostrophe/underscore
//     segment allowed while every other ASCII
//     punctuation lead was refused or invalid;
//     no payload segment starts with either
//     (PowerShell quote / non-payload folder).
//     This closes the ASCII punctuation class.
//  3. Collector taught text, backlog verdict:
//     standard_ is the real Appwrite key shape
//     (hex-gated) and joins Brevo xsmtpsib-,
//     GitLab glcbt-, Polar polar_pat_, Vercel
//     vck_, dbt dbtc_, Mintlify mint_ and Trello
//     ATTA-hex shapes stored verbatim; generic
//     cu_/rw_/private_ added only behind a
//     24+ digit+uppercase gate (slug spellings
//     pass, corpus 0 false positives, public
//     sb_publishable_/pk_prod_/pk_live_ pass).
//     Prefixed *_key/*_seed/*_pin/*_otp/*_csrf
//     assignments (quoted and unquoted) join the
//     *_secret/*_token class; sort/public/cache
//     key teaching passes (digit+letter gated).
//  4. Collector source: generic *_key params
//     (sort/public/cache/etc pass), value-gated
//     generic *_code/*_cookie params (status/
//     error code pass) and edit/update/create/
//     trigger/execute/invoke/start/stop/run/
//     copy/duplicate/move/rename token paths
//     stored verbatim; docs slugs and view/
//     search paths pass.
//  5. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 410 keys, placeholder parity.
internal static class BughuntUi1507d26Tests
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
        check(root != null, "ui1507d26: repo root found");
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

        // 1. Latin ligature/stroke folds.
        check(TrainingModes.Normalize(
                  "encyclop\u00E6dia") ==
                  "encyclopaedia" &&
              TrainingModes.Normalize("\u0152uvre") ==
                  "oeuvre" &&
              TrainingModes.Normalize("sm\u00F8r") ==
                  "smor" &&
              TrainingModes.Normalize("\u0110akovo") ==
                  "dakovo" &&
              TrainingModes.Normalize("\u0141\u00F3d\u017A")
                  == "l\u00F3d\u017A" &&
              TrainingModes.Normalize("\u00DEing") ==
                  "thing" &&
              TrainingModes.Normalize("e\u00F0e") == "ede" &&
              Toks("encyclop\u00E6dia") ==
                  "encyclopaedia" &&
              Toks("\u0152uvre") == "oeuvre" &&
              TrainingModes.Normalize("\u0132ssel") ==
                  "ijssel" &&
              TrainingModes.Normalize("\u017Fort") ==
                  "sort",
            "ui1507d26: latin ligature/stroke folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui1507d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer leading apostrophe/underscore.
        check(iss.Contains("Seg[1] = ''''") &&
              iss.Contains("Seg[1] = '_'"),
            "ui1507d26: installer leading apostrophe/underscore segment refused");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("standard_[0-9a-f]") &&
              ingest.Contains("xsmtpsib-") &&
              ingest.Contains("glcbt-") &&
              ingest.Contains("polar_pat_") &&
              ingest.Contains("vck_") &&
              ingest.Contains("dbtc_") &&
              ingest.Contains("mint_") &&
              ingest.Contains("ATTA[0-9a-f]") &&
              ingest.Contains("(?:cu|rw|private)_"),
            "ui1507d26: collector appwrite/brevo/gitlab/polar/vercel/dbt/mintlify/trello + gated cu/rw/private");
        check(ingest.Contains(
                "(?:key|seed|pin|otp|csrf|salt)"),
            "ui1507d26: collector prefixed key/seed/pin/otp/csrf assignments");
        check(ingest.Contains("endswith('_key')") &&
              ingest.Contains("endswith('_code')") &&
              ingest.Contains("endswith('_cookie')") &&
              ingest.Contains("edit|update|create"),
            "ui1507d26: collector generic params/token paths");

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
            "ui1507d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1507d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1507d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui1507d26 pin: fa/en 410 keys, placeholder parity");
    }
}
