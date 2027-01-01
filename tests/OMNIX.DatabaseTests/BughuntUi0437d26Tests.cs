using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 04:37 Kabul (base a0340f6 ui0407d26):
//  1. Trainer/collector parity: Kashmiri yeh U+0620,
//     keheh variants U+063B/U+063C, Farsi-yeh variants
//     U+063D-U+063F, dotless beh/qaf U+066E/U+066F,
//     yeh-three-dots U+06D1, dal/reh inverted-V
//     U+06EE/U+06EF, sheen/dad/ghain dot-below
//     U+06FA-U+06FC, heh inverted-V U+06FF and small
//     Farsi yeh U+08C9 are the same letter-variant
//     class as the already-folded families, but folded
//     nowhere. Corpus carries 0x: no re-baseline.
//  2. Arabic number signs U+0600-U+0605 (Cf) and
//     Extended-A marks U+08CA-U+08D2 are the same
//     annotation class as the stripped U+0610-U+061A /
//     U+08D3-U+08FF (the 08D3 floor left 08CA-08D2
//     behind), but kept: Normalize graded a correct
//     answer wrong, Tokenize/collector split the word.
//  3. Collector taught text: Perplexity pplx-, Stripe
//     whsec_, Google GOCSPX-, Supabase sb_secret_,
//     Brevo xkeysib-, Heroku HRKU-, Alibaba LTAI,
//     Tencent AKID, AWS ABIA/ACCA/AGPA/AIDA/AIPA/
//     ANPA/ANVA/APKA/AROA/ASCA access-key prefixes,
//     Notion secret_, Facebook EAACEdEose0cBA and
//     LaunchDarkly sdk-/mob- UUID shapes stored
//     verbatim (probed None on base).
//  4. Collector source: passphrase/passcode,
//     subscription/shared/account/storage key and
//     connection_string/database_url params,
//     value-gated recovery/backup/device/mfa/login
//     codes, and sso/enroll/provision/setup/install/
//     revoke/deactivate token paths (16+ digit+letter
//     bar) stored verbatim; docs slugs, sort_key and
//     short code values pass.
//  5. Installer: SafePayloadRelativePath refused
//     control/DEL segment chars but allowed non-ASCII,
//     while the manifest saver refuses non-ASCII lines
//     (AnsiString mangles them; a DBCS trail byte can
//     even decode as a separator). Saver/sweep parity:
//     refuse Ord > 127, shipped payload is ASCII.
//  6. UI exact-rule pins (Ali): top row Chat|Templates|
//     Settings|menu only, no OMNIX label, black chat
//     background, Waiting for model only, no Still
//     waiting, fa/en 412 keys, placeholder parity.
internal static class BughuntUi0437d26Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0437d26: repo root found");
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

        // 1. Letter-variant folds.
        check(Toks("م\u0620ز") == Toks("میز") &&
              Toks("م\u063Dز") == Toks("میز") &&
              Toks("م\u063Eز") == Toks("میز") &&
              Toks("م\u063Fز") == Toks("میز") &&
              TrainingModes.Normalize("م\u0620ز") ==
              TrainingModes.Normalize("میز"),
            "ui0437d26: kashmiri/farsi-yeh variants fold");
        check(Toks("\u063Bتاب") == Toks("کتاب") &&
              Toks("\u063Cتاب") == Toks("کتاب") &&
              TrainingModes.Normalize("\u063Bتاب") ==
              TrainingModes.Normalize("کتاب"),
            "ui0437d26: keheh dot variants fold to kaf");
        check(Toks("جد\u066Eول") == Toks("جدبول") &&
              Toks("\u066Fلم") == Toks("قلم") &&
              TrainingModes.Normalize("\u066Fلم") ==
              TrainingModes.Normalize("قلم"),
            "ui0437d26: dotless beh/qaf fold");
        check(Toks("م\u06D1ز") == Toks("میز") &&
              Toks("م\u08C9ز") == Toks("میز") &&
              Toks("ج\u06EEول") == Toks("جدول") &&
              Toks("کا\u06EF") == Toks("کار"),
            "ui0437d26: yeh-three-dots/small-yeh/dal/reh fold");
        check(Toks("\u06FAهر") == Toks("شهر") &&
              Toks("\u06FBرب") == Toks("ضرب") &&
              Toks("\u06FCم") == Toks("غم") &&
              Toks("مدرس\u06FF") == Toks("مدرسه") &&
              TrainingModes.Normalize("مدرس\u06FF") ==
              TrainingModes.Normalize("مدرسه"),
            "ui0437d26: sheen/dad/ghain/heh dot variants fold");

        // 2. Number signs / Extended-A marks strip-join.
        check(Toks("جد\u0600ول") == Toks("جدول") &&
              TrainingModes.Normalize("جد\u0605ول") ==
              TrainingModes.Normalize("جدول"),
            "ui0437d26: Arabic number signs strip, never split");
        check(Toks("جد\u08CAول") == Toks("جدول") &&
              Toks("جد\u08D2ول") == Toks("جدول") &&
              TrainingModes.Normalize("جد\u08CCول") ==
              TrainingModes.Normalize("جدول"),
            "ui0437d26: Extended-A marks U+08CA-U+08D2 strip");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0437d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("pplx-") &&
              ingest.Contains("whsec_") &&
              ingest.Contains("GOCSPX-") &&
              ingest.Contains("sb_secret_") &&
              ingest.Contains("xkeysib-") &&
              ingest.Contains("HRKU-"),
            "ui0437d26: collector wider token shapes A");
        check(ingest.Contains("LTAI") &&
              ingest.Contains("AKID") &&
              ingest.Contains("ABIA") &&
              ingest.Contains("AROA") &&
              ingest.Contains("EAACEdEose0cBA") &&
              ingest.Contains("sdk|mob"),
            "ui0437d26: collector wider token shapes B");
        check(ingest.Contains("passphrase") &&
              ingest.Contains("subscription_key") &&
              ingest.Contains("connection_string") &&
              ingest.Contains("recovery_code"),
            "ui0437d26: collector secret params wider");
        check(ingest.Contains("sso|enroll") &&
              ingest.Contains("provision") &&
              ingest.Contains("deactivate"),
            "ui0437d26: collector token paths wider");
        check(ingest.Contains("\\u066e") &&
              ingest.Contains("\\u06ff") &&
              ingest.Contains("\\u08c9") &&
              ingest.Contains("\\u08ca"),
            "ui0437d26: collector fold/mark norm parity");

        // 5. Installer non-ASCII segment refusal.
        check(iss.Contains("Ord(Seg[J]) >= 127"),
            "ui0437d26: installer non-ASCII segment refused");

        // 6. UI exact-rule pins + fa/en parity.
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
              workspace.Contains("Content=\"☰\"") &&
              !workspace.Contains("Content=\"OMNIX\"") &&
              !workspace.Contains("Text=\"OMNIX\"") &&
              dark.Contains(
                  "x:Key=\"C.Background\">#000000<"),
            "ui0437d26 pin: top row, no OMNIX label, black bg");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting"),
            "ui0437d26 pin: Waiting for model only, fa key present");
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
            "ui0437d26 pin: fa/en 412 keys, placeholder parity");
    }
}
