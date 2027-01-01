using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 05:07 Kabul (base c4696e3 ui0437d26):
//  1. Trainer/collector parity, backlog from ui0437d26:
//     Arabic Supplement U+0750-U+077F and Extended-B
//     letters U+0870-U+088E/U+08A0-U+08C8 are the same
//     letter-variant class as the already-folded
//     families (base letter verified from the Unicode
//     name of every codepoint; peh/tcheh/gaf/tteh keep
//     their own Persian base, never beh/jeem/kaf/teh),
//     but folded nowhere. Corpus carries 0x of both
//     ranges: no re-baseline, split unchanged.
//  2. Extended-B non-letters: tatweel variants
//     U+0883-U+0885, baseline/raised dots U+0887/U+0888,
//     vertical tail U+088E, pound/piastre Cf marks
//     U+0890/U+0891 and Quranic marks U+0898-U+089F
//     kept/split words like the stripped annotation
//     class (U+08CA-U+08FF floor left them behind).
//  3. Collector taught text: Databricks dapi, Postman
//     PMAK-, Contentful CFPAT-, Langfuse pk-lf-/sk-lf-,
//     Helicone sk-helicone-, Deno ddp_, Stytch
//     secret-token-, Cerebras csk- and DigitalOcean
//     do.o1_ token shapes, plus passphrase/passcode,
//     subscription/shared/account/storage key,
//     connection_string/database_url and value-gated
//     code assignments stored verbatim (probed None).
//  4. Collector source: server/service/client/app/
//     webhook/deploy/integration/partner key params,
//     value-gated totp/sms/email/signin/signup/pin/
//     confirm/activation codes, and optout/checkout/
//     invoice/voucher/
//     gift-card/ticket/billing/payment token paths
//     (16+ digit+letter bar) stored verbatim; docs
//     slugs, sort/partition/public/foreign/unique/
//     primary key and short code values pass.
//  5. Installer: SafePayloadRelativePath refused
//     Ord < 32 and Ord > 127 but allowed DEL (127),
//     which the manifest saver refuses (Ord = 127):
//     a resealed DEL segment never came from the saver
//     and aimed the sweep at a name DeleteFile can
//     never match. Saver/sweep parity: Ord >= 127.
//  6. UI exact-rule pins (Ali): top row Chat|Templates|
//     Settings|menu only, no OMNIX label, black chat
//     background, Waiting for model only, no Still
//     waiting, fa/en 412 keys, placeholder parity.
internal static class BughuntUi0507d26Tests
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

    private static bool Fold(char variant, char baseLetter)
    {
        return Toks("جد" + variant + "ول") ==
               Toks("جد" + baseLetter + "ول") &&
               TrainingModes.Normalize("جد" + variant + "ول") ==
               TrainingModes.Normalize("جد" + baseLetter + "ول");
    }

    private static bool Strip(char mark)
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
        check(root != null, "ui0507d26: repo root found");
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

        // 1a. Arabic Supplement U+0750-U+077F folds.
        check(Fold('\u0750', '\u0628') && Fold('\u0756', '\u0628') &&
              Fold('\u0757', '\u062D') && Fold('\u0759', '\u062F') &&
              Fold('\u075B', '\u0631') && Fold('\u075C', '\u0633') &&
              Fold('\u075D', '\u0639') && Fold('\u075F', '\u0639'),
            "ui0507d26: supplement beh/hah/dal/reh/seen/ain fold");
        check(Fold('\u0760', '\u0641') && Fold('\u0762', '\u06A9') &&
              Fold('\u0764', '\u06A9') && Fold('\u0765', '\u0645') &&
              Fold('\u0767', '\u0646') && Fold('\u076A', '\u0644') &&
              Fold('\u076C', '\u0631') && Fold('\u076E', '\u062D'),
            "ui0507d26: supplement feh/keheh/meem/noon/lam fold");
        check(Fold('\u0770', '\u0633') && Fold('\u0773', '\u0627') &&
              Fold('\u0775', '\u06CC') && Fold('\u0778', '\u0648') &&
              Fold('\u077A', '\u06CC') && Fold('\u077C', '\u062D') &&
              Fold('\u077E', '\u0633') && Fold('\u077F', '\u06A9'),
            "ui0507d26: supplement alef/yeh/waw/kaf fold");

        // 1b. Extended-B letters U+0870-U+08C8 folds.
        check(Fold('\u0870', '\u0627') && Fold('\u0882', '\u0627') &&
              Fold('\u0886', '\u06CC') && Fold('\u0889', '\u0646') &&
              Fold('\u088A', '\u062D') && Fold('\u088B', '\u0637') &&
              Fold('\u088D', '\u06A9'),
            "ui0507d26: extended-B alef/yeh/noon/hah/tah fold");
        check(Fold('\u08A0', '\u0628') && Fold('\u08A2', '\u062C') &&
              Fold('\u08A4', '\u0641') && Fold('\u08A5', '\u0642') &&
              Fold('\u08A6', '\u0644') && Fold('\u08A7', '\u0645') &&
              Fold('\u08A8', '\u06CC') && Fold('\u08AA', '\u0631') &&
              Fold('\u08AB', '\u0648') && Fold('\u08AC', '\u06CC') &&
              Fold('\u08AD', '\u0627') && Fold('\u08AE', '\u062F') &&
              Fold('\u08AF', '\u0635'),
            "ui0507d26: extended-B beh/jeem/feh/qaf/sad fold");
        check(Fold('\u08B0', '\u06AF') && Fold('\u08B1', '\u0648') &&
              Fold('\u08B2', '\u0632') && Fold('\u08B3', '\u0639') &&
              Fold('\u08B4', '\u06A9') && Fold('\u08B6', '\u0628') &&
              Fold('\u08B7', '\u067E') && Fold('\u08B8', '\u062A') &&
              Fold('\u08BB', '\u0641') && Fold('\u08BC', '\u0642') &&
              Fold('\u08BD', '\u0646') && Fold('\u08BE', '\u067E') &&
              Fold('\u08C0', '\u0679') && Fold('\u08C1', '\u0686') &&
              Fold('\u08C2', '\u06A9') && Fold('\u08C3', '\u063A') &&
              Fold('\u08C5', '\u062C') && Fold('\u08C7', '\u0644') &&
              Fold('\u08C8', '\u06AF'),
            "ui0507d26: extended-B gaf/peh/tcheh/graf fold");

        // 2. Extended-B non-letters strip, never split.
        check(Strip('\u0883') && Strip('\u0885') &&
              Strip('\u0887') && Strip('\u0888') &&
              Strip('\u088E') && Strip('\u0890') &&
              Strip('\u0891') && Strip('\u0898') &&
              Strip('\u089F'),
            "ui0507d26: extended-B tatweel/dot/Cf/marks strip");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0507d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("dapi") && ingest.Contains("PMAK-") &&
              ingest.Contains("CFPAT-") && ingest.Contains("pk-lf-") &&
              ingest.Contains("ddp_"),
            "ui0507d26: collector wider token shapes A");
        check(ingest.Contains("secret-token-") &&
              ingest.Contains("do\\.o1_") &&
              ingest.Contains("passphrase") &&
              ingest.Contains("subscription[-_]?key"),
            "ui0507d26: collector wider token shapes B");
        check(ingest.Contains("server_key") &&
              ingest.Contains("webhook_key") &&
              ingest.Contains("totp_code") &&
              ingest.Contains("activation_code"),
            "ui0507d26: collector secret params wider");
        check(ingest.Contains("optout") &&
              ingest.Contains("checkout") &&
              ingest.Contains("gift[-_]card") &&
              ingest.Contains("payment"),
            "ui0507d26: collector token paths wider");
        check(ingest.Contains("0x0750") &&
              ingest.Contains("0x0870") &&
              ingest.Contains("0x0898"),
            "ui0507d26: collector fold/mark norm parity");

        // 5. Installer DEL segment refusal.
        check(iss.Contains("Ord(Seg[J]) >= 127"),
            "ui0507d26: installer DEL segment refused");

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
            "ui0507d26 pin: top row, no OMNIX label, black bg");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting"),
            "ui0507d26 pin: Waiting for model only, fa key present");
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
            "ui0507d26 pin: fa/en 412 keys, placeholder parity");
    }
}
