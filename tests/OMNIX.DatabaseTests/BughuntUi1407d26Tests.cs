using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 14:07 Kabul (base 3809c17 ui0737d26):
//  1. Backlog scripts: main-block Arabic extended
//     letters U+067A-U+06BF (teh/beh/hah/dal/reh/
//     seen/sad/tah/ain/feh/qaf/kaf/gaf/lam/noon
//     dot/ring/hamza variants, dotless feh, noon
//     ghunna) folded nowhere while Supplement/
//     Extended-B siblings folded (ui0507d26): the
//     variant spelling graded/routed/keyed apart
//     from the base letter. Fold to the base from
//     each Unicode name; Persian/Urdu bases tteh/
//     peh/tcheh/ddal/rreh/jeh/keheh/gaf and the
//     ng/ngoeh letters stay distinct (pinned),
//     hah-hamza U+0681 stays (corpus 3x, folding
//     needs a split re-baseline). Corpus carries
//     0x of every folded letter, split unchanged.
//  2. Backlog installer: leading '('/')'/'&'/';'
//     segment allowed while space/dot/#/-/+/~ and
//     =/@/!/% refused; no payload segment starts
//     with any of them (cmd grouping/separator).
//  3. Collector taught text: Paddle pdl_*_apikey_,
//     Polar polar_oat_, Zuplo zpka_, Vault hvr.,
//     Volcengine AKLT, DeepL uuid:fx, Brave BSA,
//     Octopus API-<26> and GitLab glagent- token
//     shapes stored verbatim (probed None; corpus
//     0 false positives; sb_publishable_ is a
//     public key and passes), and unquoted
//     prefixed *_credential assignments stored
//     verbatim while *_secret/*_token/*_code/
//     *_password/*_passphrase were refused.
//  4. Collector source: captcha/challenge key
//     and cookie/jwt/bearer/csrf/challenge/
//     captcha code params and like/unlike/repost/
//     reply/comment/message/notify/schedule/book/
//     reserve/order/print token paths stored
//     verbatim; docs slugs and sort/public key
//     and status/error code pass.
//  5. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 412 keys, placeholder parity.
internal static class BughuntUi1407d26Tests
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
        check(root != null, "ui1407d26: repo root found");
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

        // 1. Main-block extended letters fold to base.
        int[] pairs =
        {
            0x067A, 0x0679, 0x067B, 0x0628, 0x067C, 0x062A, 0x067D, 0x062A,
            0x067F, 0x062A, 0x0680, 0x0628, 0x0682, 0x062D, 0x0683, 0x0646,
            0x0684, 0x062F, 0x0685, 0x062D, 0x0687, 0x0686, 0x0689, 0x062F,
            0x068A, 0x062F, 0x068B, 0x062F, 0x068C, 0x062F, 0x068D, 0x0688,
            0x068E, 0x062F, 0x068F, 0x062F, 0x0690, 0x062F, 0x0692, 0x0631,
            0x0693, 0x0631, 0x0694, 0x0631, 0x0695, 0x0631, 0x0696, 0x0631,
            0x0697, 0x0631, 0x0699, 0x0631, 0x069A, 0x0633, 0x069B, 0x0633,
            0x069C, 0x0633, 0x069D, 0x0635, 0x069E, 0x0635, 0x069F, 0x0637,
            0x06A0, 0x0639, 0x06A1, 0x0641, 0x06A2, 0x0641, 0x06A3, 0x0641,
            0x06A4, 0x0641, 0x06A5, 0x0641, 0x06A6, 0x067E, 0x06A7, 0x0642,
            0x06A8, 0x0642, 0x06AC, 0x06A9, 0x06AE, 0x06A9, 0x06B0, 0x06AF,
            0x06B2, 0x06AF, 0x06B3, 0x06AF, 0x06B4, 0x06AF, 0x06B5, 0x0644,
            0x06B6, 0x0644, 0x06B7, 0x0644, 0x06B8, 0x0644, 0x06B9, 0x0646,
            0x06BA, 0x0646, 0x06BB, 0x0646, 0x06BC, 0x0646, 0x06BD, 0x0646,
            0x06BF, 0x0686,
        };
        bool folds = pairs.Length == 114;
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            string variant = "\u062C\u062F\u0648\u0644 " +
                (char)pairs[i];
            string baseForm = "\u062C\u062F\u0648\u0644 " +
                (char)pairs[i + 1];
            // Base letters that themselves fold in
            // Normalize/Tokenize (kaf U+0643 is not a
            // target here; keheh/peh/tcheh/gaf/tteh/
            // ddal are bases) compare through the
            // same pipeline, so equality is exact.
            if (TrainingModes.Normalize(variant) !=
                    TrainingModes.Normalize(baseForm) ||
                Toks(variant) != Toks(baseForm))
                folds = false;
        }
        check(folds,
            "ui1407d26: main-block extended letters fold");
        // Bases stay distinct letters (pinned).
        int[] bases =
        {
            0x0679, 0x067E, 0x0681, 0x0686, 0x0688,
            0x0691, 0x0698, 0x06A9, 0x06AF, 0x06AD,
            0x06B1
        };
        bool distinct = true;
        for (int i = 0; i < bases.Length; i++)
        {
            string s = "\u062C\u062F\u0648\u0644 " + (char)bases[i];
            if (TrainingModes.Normalize(s) != s ||
                Toks(s) != "\u062C\u062F\u0648\u0644|" + (char)bases[i])
                distinct = false;
            for (int j = i + 1; j < bases.Length; j++)
                if (TrainingModes.Normalize(
                        ((char)bases[i]).ToString()) ==
                    TrainingModes.Normalize(
                        ((char)bases[j]).ToString()))
                    distinct = false;
        }
        check(distinct,
            "ui1407d26: persian/urdu bases pinned distinct");

        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui1407d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer leading cmd grouping/separators.
        check(iss.Contains("Seg[1] = '('") &&
              iss.Contains("Seg[1] = ')'") &&
              iss.Contains("Seg[1] = '&'") &&
              iss.Contains("Seg[1] = ';'"),
            "ui1407d26: installer leading (/)/&/; segment refused");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("pdl_(?:live|sdbx)_apikey_") &&
              ingest.Contains("polar_oat_") &&
              ingest.Contains("zpka_") &&
              ingest.Contains("hvr\\.") &&
              ingest.Contains("AKLT") &&
              ingest.Contains(":fx") &&
              ingest.Contains("BSA") &&
              ingest.Contains("glagent-"),
            "ui1407d26: collector paddle/polar/zuplo/vault/volc/deepl/brave/gitlab");
        check(ingest.Contains(
                "(?:secret|token|code|password|passphrase|credential|auth|signature|session|cookie|pass|pwd)"),
            "ui1407d26: collector prefixed credential assignments");
        check(ingest.Contains("'captcha_key'") &&
              ingest.Contains("'cookie_code'") &&
              ingest.Contains("like|unlike|repost"),
            "ui1407d26: collector params/token paths");
        check(ingest.Contains("0x067a") &&
              ingest.Contains("0x06b9") &&
              ingest.Contains("0x06bf"),
            "ui1407d26: collector extended-letter parity");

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
            "ui1407d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1407d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1407d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui1407d26 pin: fa/en 412 keys, placeholder parity");
    }
}
