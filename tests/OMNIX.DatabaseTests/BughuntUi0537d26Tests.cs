using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 05:37 Kabul (base 6dcfdee ui0507d26):
//  1. Backlog: Arabic Extended-C U+10EFD-U+10EFF
//     (small low word sakta/qasr/madda, Mn Quranic
//     marks, supplementary plane) split trainer
//     tokens, stayed in Normalize, and split the
//     collector dedupe key, unlike every other
//     Quranic annotation mark. Corpus carries 0x:
//     no re-baseline, split unchanged.
//  2. Presentation forms NFKC leaves behind:
//     Arabic symbol dots/ring/wasla U+FBB2-U+FBC2
//     (Sk) and the tail fragment U+FE73 (Lo) kept/
//     split words like the stripped dot/tail class
//     (U+0887/U+0888/U+088E). Honorific ligatures
//     and ornate parentheses stay split (symbols/
//     punctuation, not marks). Corpus 0x.
//  3. Collector taught text: Sonar squ_/sqa_/sqp_,
//     Pulumi pul-, Terraform atlasv1, Statsig
//     secret-, ClickUp pk_, GitBook gb_api_, ReadMe
//     rdme_, Buildkite bkua_, CircleCI CCIPAT_,
//     Vault hvb., Xata xau_, LaunchDarkly api-uuid
//     and WorkOS sk_ shapes, plus license/auth/ssh/
//     database/project/workspace/tenant/vendor/
//     merchant key and verification/security/access/
//     invite/otp/reset/auth code assignments stored
//     verbatim (probed None).
//  4. Collector source: same key names as params,
//     pairing/registration/enrollment/one-time/2fa
//     codes (value-gated), and approval/authorize/
//     callback/webhook/export/backup/restore/
//     connect/impersonate/sudo token paths (16+
//     digit+letter bar) stored verbatim; docs
//     slugs and sort/partition/public key pass.
//  5. Installer: SafePayloadRelativePath refused a
//     trailing-space segment (Win32 strips it) but
//     allowed a leading-space segment, which no
//     payload folder carries and the saver/loader
//     Trim parity never produces at line level:
//     a resealed ' dir\OMNIX.Core.dll' aimed the
//     sweep/prune at a folder that is never payload.
//  6. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX label,
//     black chat background, Waiting for model
//     only, Ctrl+C stop present, no switch-provider
//     dialog text, fa/en 412 keys, placeholder
//     parity.
internal static class BughuntUi0537d26Tests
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

    private static bool Strip(string mark)
    {
        return Toks("جد" + mark + "ول") == Toks("جدول") &&
               TrainingModes.Normalize("جد" + mark + "ول") ==
               TrainingModes.Normalize("جدول");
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
        check(root != null, "ui0537d26: repo root found");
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
        string chatView = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "ChatView.xaml.cs");

        // 1. Extended-C marks U+10EFD-U+10EFF strip-join
        // (exhaustive: the whole assigned block).
        bool extC = true;
        for (int cp = 0x10EFD; cp <= 0x10EFF; cp++)
            if (!Strip(char.ConvertFromUtf32(cp))) extC = false;
        check(extC,
            "ui0537d26: extended-C sakta/qasr/madda strip");

        // 2. Presentation-A symbols U+FBB2-U+FBC2 and
        // tail fragment U+FE73 strip-join (exhaustive).
        bool pres = true;
        for (int cp = 0xFBB2; cp <= 0xFBC2; cp++)
            if (!Strip(((char)cp).ToString())) pres = false;
        check(pres && Strip("\uFE73"),
            "ui0537d26: presentation symbols/tail strip");
        // NFKC-folded presentation ligature still folds
        // to its letters (pin, already green).
        check(Toks("جد\uFEFBول") == Toks("جدلاوول") ||
              Toks("\uFEFB") == Toks("لا"),
            "ui0537d26 pin: presentation ligature folds");

        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0537d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("sq[uap]_"),
            "ui0537d26: collector sonar token shape");
        check(ingest.Contains("pul-") &&
              ingest.Contains("atlasv1") &&
              ingest.Contains("gb_api_") &&
              ingest.Contains("rdme_"),
            "ui0537d26: collector pulumi/terraform/gitbook");
        check(ingest.Contains("bkua_") &&
              ingest.Contains("CCIPAT_") &&
              ingest.Contains("hvb\\.") &&
              ingest.Contains("xau_"),
            "ui0537d26: collector buildkite/circleci/vault");
        check(ingest.Contains("license[-_]?key") &&
              ingest.Contains("database[-_]?key") &&
              ingest.Contains("verification[-_]?code") &&
              ingest.Contains("security[-_]?code"),
            "ui0537d26: collector key/code assignments");
        check(ingest.Contains("'database_key'") &&
              ingest.Contains("'pairing_code'") &&
              ingest.Contains("approval") &&
              ingest.Contains("impersonate"),
            "ui0537d26: collector params/token paths");
        check(ingest.Contains("0x10efd") &&
              ingest.Contains("0xfbb2") &&
              ingest.Contains("0xfe73"),
            "ui0537d26: collector ext-C/presentation parity");

        // 5. Installer leading-space segment refusal.
        check(iss.Contains("Seg[1] = ' '"),
            "ui0537d26: installer leading-space segment refused");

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
            "ui0537d26 pin: top row, no OMNIX label, black bg");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !workspace.Contains("Switch provider"),
            "ui0537d26 pin: Waiting for model, Ctrl+C, no switch dlg");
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
            "ui0537d26 pin: fa/en 412 keys, placeholder parity");
    }
}
