using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 06:07 Kabul (base f42c8b5 ui0537d26):
//  1. Presentation vowel forms U+FC5E-U+FC63
//     (shadda ligatures, presentation-A) and
//     U+FE70-U+FE7F (presentation-B): FormKC
//     decomposes the isolated forms to SPACE +
//     vowel mark, so a copied word split in two
//     (Normalize graded wrong, Tokenize routed
//     apart, collector dedupe key split) while
//     the plain marks strip-join. Medial forms
//     (tatweel+mark) already joined. Corpus 0x:
//     no re-baseline, split unchanged. Arabic
//     Mathematical U+1EE00-U+1EEBB already folds
//     via FormKC (pin); operators U+1EEF0/1 stay
//     symbols like the honorific ligatures.
//  2. Collector taught text: Riot RGAPI-uuid,
//     Mailchimp hex32-usN, PayPal
//     access_token$production$, Square EAAA,
//     Liveblocks sk_prod/sk_dev, OneSignal
//     os_v2_app_, FCM AAAA...:APA91b and Modal
//     ak-/as- shapes, plus webhook/signing/api/
//     app/consumer secret, client/server/app key
//     and claim/redemption/unlock/gift code
//     assignments stored verbatim (probed None;
//     quoted *_secret already rode bare secret,
//     unquoted did not).
//  3. Collector source: claim/redemption/
//     unlock/gift code params (value-gated) and
//     consent/grant/delegate/transfer/migrate/
//     handover/accept/decline token paths (16+
//     digit+letter bar) stored verbatim; docs
//     slugs and sort/public key pass.
//  4. Installer: SafePayloadRelativePath refused
//     a leading-space segment but allowed a
//     leading-dot segment; no payload folder or
//     file starts with a dot, so a resealed
//     '.git\OMNIX.Core.dll' aimed the sweep and
//     parent prune inside a hidden non-payload
//     folder under {app}.
//  5. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 428 keys, placeholder parity.
internal static class BughuntUi0607d26Tests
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
        check(root != null, "ui0607d26: repo root found");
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

        // 1. Presentation vowel forms strip-join
        // (exhaustive: both ranges, FE75 unassigned).
        bool pres = true;
        for (int cp = 0xFC5E; cp <= 0xFC63; cp++)
            if (!Strip(((char)cp).ToString())) pres = false;
        for (int cp = 0xFE70; cp <= 0xFE7F; cp++)
            if (cp != 0xFE75 &&
                !Strip(((char)cp).ToString())) pres = false;
        check(pres,
            "ui0607d26: presentation vowel forms strip");
        // Arabic Mathematical letters already fold via
        // FormKC to their base letter (pin).
        check(Toks(char.ConvertFromUtf32(0x1EE01)) ==
              Toks("ب") &&
              TrainingModes.Normalize(
                  char.ConvertFromUtf32(0x1EE00)) ==
              TrainingModes.Normalize("ا"),
            "ui0607d26 pin: mathematical arabic folds");

        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0607d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2./3. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("RGAPI-") &&
              ingest.Contains("-us\\d") &&
              ingest.Contains("access_token\\$") &&
              ingest.Contains("EAAA"),
            "ui0607d26: collector riot/mailchimp/paypal/square");
        check(ingest.Contains("sk_(?:prod|dev)_") &&
              ingest.Contains("os_v2_app_") &&
              ingest.Contains("APA91b") &&
              ingest.Contains("a[ks]-"),
            "ui0607d26: collector liveblocks/onesignal/fcm/modal");
        check(ingest.Contains("webhook[-_]?secret") &&
              ingest.Contains("client[-_]?key") &&
              ingest.Contains("claim[-_]?code") &&
              ingest.Contains("gift[-_]?code"),
            "ui0607d26: collector secret/key/code assignments");
        check(ingest.Contains("'claim_code'") &&
              ingest.Contains("'gift_code'") &&
              ingest.Contains("consent|grant|delegate") &&
              ingest.Contains("handover"),
            "ui0607d26: collector params/token paths");
        check(ingest.Contains("0xfc5e") &&
              ingest.Contains("0xfe70"),
            "ui0607d26: collector presentation vowel parity");

        // 4. Installer leading-dot segment refusal.
        check(iss.Contains("Seg[1] = '.'"),
            "ui0607d26: installer leading-dot segment refused");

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
              workspace.Contains("Content=\"☰\"") &&
              !workspace.Contains("Content=\"OMNIX\"") &&
              !workspace.Contains("Text=\"OMNIX\"") &&
              dark.Contains(
                  "x:Key=\"C.Background\">#000000<"),
            "ui0607d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0607d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0607d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui0607d26 pin: fa/en 428 keys, placeholder parity");
    }
}
