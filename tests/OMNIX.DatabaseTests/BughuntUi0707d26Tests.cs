using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 07:07 Kabul (base f021ec0 ui0637d26):
//  1. Backlog: installer SafePayloadRelativePath
//     refused leading space/dot/#/- segments but
//     allowed a leading '+'/'~' segment; no payload
//     folder or file starts with either, so a
//     resealed '+dir\OMNIX.Core.dll' /
//     '~dir\OMNIX.Core.dll' aimed the sweep and
//     parent prune inside a non-payload folder.
//  2. Backlog pin: Siyaq symbols (Indic placeholder
//     U+1ECAC, rupee mark U+1ECB0, Ottoman marratan
//     U+1ED2E) stay symbols: Normalize keeps each
//     glyph distinct, Tokenize drops it, never a
//     decimal fold.
//  3. Fresh: decimal digits (Nd) of every other
//     script (Devanagari/Bengali/NKo/Thai/Myanmar/
//     Adlam/Hanifi Rohingya/segmented and the rest)
//     folded nowhere: Normalize kept the glyph
//     (graded wrong vs the ASCII spelling), BMP
//     digits tokenized as a distinct token and
//     supplementary digits dropped whole, so
//     different numbers collided. Fold every Nd
//     digit to ASCII in trainer + collector key.
//     Corpus carries 0x non-fa/ar/ascii Nd, split
//     19557/3951 unchanged.
//  4. Fresh: Arabic ligature U+FDCF (salaamuhu
//     alaynaa) has no NFKC fold unlike its honorific
//     siblings: Normalize kept it verbatim and
//     Tokenize dropped it. Expand to the phrase.
//     Ornate parentheses U+FD3E/U+FD3F and Arabic
//     punctuation U+061D/U+061E/U+066D/U+060E/
//     U+060F likewise kept distinct in Normalize;
//     fold to the ASCII spelling (collector key
//     already drops punctuation). Corpus 0x.
//  5. Collector taught text: Okta/1Password/
//     Infisical/Flagsmith/UptimeRobot/JFrog/Convex/
//     Mandrill/MessageBird/LiveKit/PubNub-sub/
//     Zhipu/Anyscale token shapes stored verbatim
//     (probed None), and every unquoted prefixed
//     *_secret/*_token assignment (captcha_secret,
//     webhook_token, ...) stored verbatim while the
//     quoted form already rode the bare name; root
//     fix is one prefixed secret/token name class,
//     digit+letter gated, corpus 0 false positives,
//     sort/public key still pass.
//  6. Collector source: cookie/jwt/bearer/csrf key
//     and magic/sso/biometric/fingerprint/saml/oidc
//     code params (value-gated) and enable/disable/
//     suspend/archive/delete/remove/refund/payout/
//     withdraw/upload/leave/promote/demote/assign/
//     validate/invalidate/upgrade/downgrade/optin/
//     sign/attest/certify token paths (16+
//     digit+letter bar) stored verbatim; docs slugs
//     and sort/public key pass.
//  7. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 410 keys, placeholder parity.
internal static class BughuntUi0707d26Tests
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
        check(root != null, "ui0707d26: repo root found");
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

        // 1. Installer leading '+'/'~' segment refusal.
        check(iss.Contains("Seg[1] = '+'") &&
              iss.Contains("Seg[1] = '~'"),
            "ui0707d26: installer leading +/~ segment refused");

        // 2. Siyaq symbols stay symbols (pinned).
        string[] symbols =
        {
            char.ConvertFromUtf32(0x1ECAC),
            char.ConvertFromUtf32(0x1ECB0),
            char.ConvertFromUtf32(0x1ED2E)
        };
        bool pinned = true;
        for (int i = 0; i < symbols.Length; i++)
        {
            if (TrainingModes.Normalize("جدول " + symbols[i]) !=
                "جدول " + symbols[i] ||
                Toks("جدول " + symbols[i]) != "جدول")
                pinned = false;
            for (int j = i + 1; j < symbols.Length; j++)
                if (TrainingModes.Normalize(symbols[i]) ==
                    TrainingModes.Normalize(symbols[j]))
                    pinned = false;
        }
        check(pinned,
            "ui0707d26 pin: siyaq symbols stay symbols");

        // 3. Every Nd digit script folds to ASCII
        // (zero codepoint of each Nd block).
        int[] zeroes =
        {
            0x07C0, 0x0966, 0x09E6, 0x0A66, 0x0AE6,
            0x0B66, 0x0BE6, 0x0C66, 0x0CE6, 0x0D66,
            0x0DE6, 0x0E50, 0x0ED0, 0x0F20, 0x1040,
            0x1090, 0x17E0, 0x1810, 0x1946, 0x19D0,
            0x1A80, 0x1A90, 0x1B50, 0x1BB0, 0x1C40,
            0x1C50, 0xA620, 0xA8D0, 0xA900, 0xA9D0,
            0xA9F0, 0xAA50, 0xABF0, 0x104A0, 0x10D30,
            0x11066, 0x110F0, 0x11136, 0x111D0,
            0x112F0, 0x11450, 0x114D0, 0x11650,
            0x116C0, 0x11730, 0x118E0, 0x11950,
            0x11C50, 0x11D50, 0x11DA0, 0x11F50,
            0x16A60, 0x16AC0, 0x16B50, 0x1D7CE,
            0x1D7D8, 0x1D7E2, 0x1D7EC, 0x1D7F6,
            0x1E140, 0x1E2F0, 0x1E4F0, 0x1E950,
            0x1FBF0
        };
        bool digits = true;
        string badZero = "";
        foreach (int zero in zeroes)
        {
            string s = "";
            for (int d = 0; d < 10; d++)
                s += char.ConvertFromUtf32(zero + d);
            if (TrainingModes.Normalize("جدول " + s) !=
                "جدول 0123456789" ||
                Toks("جدول " + s) != "جدول|0123456789")
            { digits = false; badZero += " " + zero.ToString("X"); }
        }
        check(digits,
            "ui0707d26: all Nd digit scripts fold" + badZero);

        // 4. U+FDCF ligature expands; ornate parens
        // and remaining Arabic punctuation fold.
        string lig = "\uFDCF";
        bool punct =
            TrainingModes.Normalize(lig + " جدول") ==
                TrainingModes.Normalize("سلامه علینا جدول") &&
            Toks(lig + " جدول") ==
                Toks("سلامه علینا جدول") &&
            TrainingModes.Normalize("\uFD3Fجدول\uFD3E") ==
                TrainingModes.Normalize("(جدول)") &&
            TrainingModes.Normalize("جدول\u061D") ==
                TrainingModes.Normalize("جدول.") &&
            TrainingModes.Normalize("جدول\u061E") ==
                TrainingModes.Normalize("جدول...") &&
            TrainingModes.Normalize("جدول\u066D") ==
                TrainingModes.Normalize("جدول*") &&
            TrainingModes.Normalize("جدول\u060Eلیست") ==
                TrainingModes.Normalize("جدول/لیست") &&
            TrainingModes.Normalize("جدول\u060Fلیست") ==
                TrainingModes.Normalize("جدول/لیست") &&
            Toks("\uFD3Fجدول\uFD3E") == Toks("(جدول)");
        check(punct,
            "ui0707d26: fdcf ligature + arabic punct folds");

        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0707d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 5./6. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("ops_eyJ") &&
              ingest.Contains("AKCp") &&
              ingest.Contains("sub-c-") &&
              ingest.Contains("esecret_"),
            "ui0707d26: collector 1pass/jfrog/pubnub/anyscale");
        check(ingest.Contains("ser\\.") &&
              ingest.Contains("st\\.") &&
              ingest.Contains("prod|dev|preview") &&
              ingest.Contains("live_"),
            "ui0707d26: collector flagsmith/infisical/convex/messagebird");
        check(ingest.Contains("md-") &&
              ingest.Contains("API(?=") &&
              ingest.Contains("00(?="),
            "ui0707d26: collector mandrill/livekit/okta/zhipu/uptimerobot");
        check(ingest.Contains(
                "(?:[a-z]+[-_])+(?:secret|token|code|password|passphrase|credential|auth|signature|session|cookie|pass|pwd)"),
            "ui0707d26: collector prefixed secret/token assignments");
        check(ingest.Contains("'cookie_key'") &&
              ingest.Contains("'magic_code'") &&
              ingest.Contains("enable|disable|suspend"),
            "ui0707d26: collector params/token paths");
        check(ingest.Contains("0xfdcf") &&
              ingest.Contains("0x07c0") &&
              ingest.Contains("0x1e950"),
            "ui0707d26: collector ligature/Nd-digit parity");

        // 7. UI exact-rule pins + fa/en parity.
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
            "ui0707d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0707d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0707d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui0707d26 pin: fa/en 410 keys, placeholder parity");
    }
}
