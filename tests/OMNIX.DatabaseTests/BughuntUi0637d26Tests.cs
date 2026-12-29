using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 06:37 Kabul (base 357ac47 ui0607d26):
//  1. Backlog: Rumi U+10E60-U+10E7E, Indic Siyaq
//     U+1EC71-U+1ECB4 and Ottoman Siyaq
//     U+1ED01-U+1ED3D numerals have no NFKC fold:
//     Normalize kept the glyph (graded wrong vs the
//     decimal spelling) and Tokenize dropped the
//     surrogate pair whole, so different numbers
//     collided on one token stream. Fold each glyph
//     to its decimal/fraction spelling (placeholder,
//     rupee mark and marratan stay symbols). Corpus
//     0x all three ranges, split unchanged.
//  2. Backlog: honorific ligatures U+FD40-U+FD4F
//     and U+FDFD-U+FDFF (bismillah/subhaanahu/azza)
//     have no NFKC decomposition unlike U+FDFA:
//     Normalize kept them verbatim and Tokenize
//     dropped them, so the ligature spelling routed
//     and graded apart from the expanded phrase.
//     Expand to the phrase. Corpus 0x.
//  3. Fresh: Arabic punctuation U+060C/U+061B/
//     U+061F/U+066A/U+066B/U+066C/U+0609/U+060A/
//     U+060D kept distinct in Normalize, so the
//     Persian spelling graded wrong vs the ASCII
//     one (corpus carries U+061F 6649x, U+060C 80x;
//     Tokenize splits both, split unchanged; the
//     collector key already drops punctuation).
//  4. Collector taught text: Salesforce/Zoho/
//     Asana/Sourcegraph/Grafana-cloud/Sentry-DSN/
//     PubNub-pub/Ably/Twitch/Instagram/X-bearer/
//     WhatsApp-EAA/Roblox/Mem0/Chroma/Telnyx/
//     Bitbucket-old/Fal token shapes, consumer/
//     partner/service/deploy/integration/webhook
//     key + voucher/coupon/promo/discount/referral/
//     invitation/confirmation/pairing/registration/
//     enrollment/one-time code assignments and
//     unquoted jwt/session/cookie/encryption/
//     master/shared/server secret + bearer/id/csrf/
//     api token assignments stored verbatim (probed
//     None; quoted *_secret/*_token already rode
//     the bare names, unquoted did not).
//  5. Collector source: voucher/coupon/promo/
//     discount/referral/invitation code params
//     (value-gated) and unlock/approve/reject/deny/
//     cancel/renew/pause/resume/deploy/rollback/
//     publish/unpublish/unshare/clone/import/sync/
//     pairing/passwordless/saml/oidc token paths
//     (16+ digit+letter bar) stored verbatim; docs
//     slugs and sort/public key pass.
//  6. Installer backlog: SafePayloadRelativePath
//     refused leading-space/dot segments but allowed
//     a leading '#'/'-' segment; no payload folder
//     or file starts with either, so a resealed
//     '#dir\OMNIX.Core.dll' / '-dir\OMNIX.Core.dll'
//     aimed the sweep and parent prune inside a
//     non-payload folder under {app}.
//  7. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 410 keys, placeholder parity.
internal static class BughuntUi0637d26Tests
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

    private static bool Folds(int cp, string expected)
    {
        string glyph = char.ConvertFromUtf32(cp);
        string tokExpected = expected.Replace("\u2044", "|");
        return TrainingModes.Normalize("جدول " + glyph) ==
               "جدول " + expected &&
               Toks("جدول " + glyph) == "جدول|" + tokExpected;
    }

    private static bool AllFold(int first, string[] expected)
    {
        for (int i = 0; i < expected.Length; i++)
            if (expected[i] != null &&
                !Folds(first + i, expected[i]))
                return false;
        return true;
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
        check(root != null, "ui0637d26: repo root found");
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

        // 1. Rumi / Indic Siyaq / Ottoman Siyaq
        // numerals fold to the decimal spelling
        // (exhaustive; null = symbol stays).
        check(AllFold(0x10E60, new[]
            {
                "1", "2", "3", "4", "5", "6", "7", "8", "9",
                "10", "20", "30", "40", "50", "60", "70",
                "80", "90", "100", "200", "300", "400",
                "500", "600", "700", "800", "900",
                "1\u20442", "1\u20444", "1\u20443",
                "2\u20443"
            }),
            "ui0637d26: rumi numerals fold");
        check(AllFold(0x1EC71, new[]
            {
                "1", "2", "3", "4", "5", "6", "7", "8", "9",
                "10", "20", "30", "40", "50", "60", "70",
                "80", "90", "100", "200", "300", "400",
                "500", "600", "700", "800", "900",
                "1000", "2000", "3000", "4000", "5000",
                "6000", "7000", "8000", "9000",
                "10000", "20000", "30000", "40000",
                "50000", "60000", "70000", "80000",
                "90000", "100000", "200000", "100000",
                "10000000", "20000000",
                "1", "2", "3", "4", "5", "6", "7", "8", "9",
                null, "1\u20444", "1\u20442", "3\u20444",
                null, "1", "2", "10000", "100000"
            }),
            "ui0637d26: indic siyaq numerals fold");
        check(AllFold(0x1ED01, new[]
            {
                "1", "2", "3", "4", "5", "6", "7", "8", "9",
                "10", "20", "30", "40", "50", "60", "70",
                "80", "90", "100", "200", "300", "400",
                "500", "600", "700", "800", "900",
                "1000", "2000", "3000", "4000", "5000",
                "6000", "7000", "8000", "9000",
                "10000", "20000", "30000", "40000",
                "50000", "60000", "70000", "80000",
                "90000", null,
                "2", "3", "4", "5", "6", "7", "8", "9",
                "10", "400", "600", "2000", "10000",
                "1\u20442", "1\u20446"
            }),
            "ui0637d26: ottoman siyaq numerals fold");

        // 2. Honorific ligatures expand to the phrase.
        string[] phrases =
        {
            "رحمه الله", "رضي الله عنه", "رضي الله عنها",
            "رضي الله عنهم", "رضي الله عنهما",
            "رضي الله عنهن", "صلى الله عليه وآله",
            "عليه السلام", "عليهم السلام",
            "عليهما السلام", "عليه الصلاة والسلام",
            "قدس سره", "صلى الله عليه وآله وسلم",
            "عليها السلام", "تبارك وتعالى", "رحمهم الله"
        };
        bool honor = true;
        for (int i = 0; i < phrases.Length; i++)
        {
            string lig = ((char)(0xFD40 + i)).ToString();
            if (TrainingModes.Normalize("احمد " + lig) !=
                TrainingModes.Normalize("احمد " + phrases[i]) ||
                Toks("احمد " + lig) !=
                Toks("احمد " + phrases[i]))
                honor = false;
        }
        string[] tail = { "بسم الله الرحمن الرحيم",
            "سبحانه وتعالى", "عز وجل" };
        for (int i = 0; i < tail.Length; i++)
        {
            string lig = ((char)(0xFDFD + i)).ToString();
            if (TrainingModes.Normalize(lig + " جدول") !=
                TrainingModes.Normalize(tail[i] + " جدول") ||
                Toks(lig + " جدول") !=
                Toks(tail[i] + " جدول"))
                honor = false;
        }
        check(honor,
            "ui0637d26: honorific ligatures expand");

        // 3. Arabic punctuation folds in Normalize;
        // Tokenize splits both spellings identically.
        bool punct =
            TrainingModes.Normalize("جدول، لیست") ==
                TrainingModes.Normalize("جدول, لیست") &&
            TrainingModes.Normalize("جدول؛ لیست") ==
                TrainingModes.Normalize("جدول; لیست") &&
            TrainingModes.Normalize("جدول؟") ==
                TrainingModes.Normalize("جدول?") &&
            TrainingModes.Normalize("۵٪") ==
                TrainingModes.Normalize("5%") &&
            TrainingModes.Normalize("۱٫۵") ==
                TrainingModes.Normalize("1.5") &&
            TrainingModes.Normalize("۱٬۰۰۰") ==
                TrainingModes.Normalize("1,000") &&
            TrainingModes.Normalize("۵؉") ==
                TrainingModes.Normalize("5\u2030") &&
            TrainingModes.Normalize("۵؊") ==
                TrainingModes.Normalize("5\u2031") &&
            TrainingModes.Normalize("۱۴۰۵؍۰۱") ==
                TrainingModes.Normalize("1405/01") &&
            Toks("۱٫۵") == Toks("1.5") &&
            Toks("جدول؟") == Toks("جدول?");
        check(punct,
            "ui0637d26: arabic punctuation folds");

        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0637d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 4./5. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("00D[A-Za-z0-9]") &&
              ingest.Contains("1000\\.") &&
              ingest.Contains("sgp_") &&
              ingest.Contains("glc_"),
            "ui0637d26: collector salesforce/zoho/asana/sourcegraph/grafana");
        check(ingest.Contains("sentry\\.io") &&
              ingest.Contains("pub-c-") &&
              ingest.Contains("oauth:[a-z0-9]") &&
              ingest.Contains("IGQVJ"),
            "ui0637d26: collector sentry/pubnub/ably/twitch/instagram");
        check(ingest.Contains("%3D") &&
              ingest.Contains("EAA[A-Za-z0-9_-]") &&
              ingest.Contains("WARNING:-DO-NOT-SHARE") &&
              ingest.Contains("ATCTT3xFfGN0"),
            "ui0637d26: collector x/whatsapp/roblox/mem0/chroma/telnyx/bitbucket/fal");
        check(ingest.Contains("consumer[-_]?key") &&
              ingest.Contains("voucher[-_]?code") &&
              ingest.Contains("one[-_]?time[-_]?code") &&
              ingest.Contains("jwt[-_]?secret"),
            "ui0637d26: collector key/code/secret/token assignments");
        check(ingest.Contains("'voucher_code'") &&
              ingest.Contains("'invitation_code'") &&
              ingest.Contains("unlock|approve|reject") &&
              ingest.Contains("passwordless"),
            "ui0637d26: collector params/token paths");
        check(ingest.Contains("0x10e60") &&
              ingest.Contains("0x1ec71") &&
              ingest.Contains("0x1ed01") &&
              ingest.Contains("0xfd40") &&
              ingest.Contains("0xfdfd"),
            "ui0637d26: collector numeral/honorific parity");

        // 6. Installer leading '#'/'-' segment refusal.
        check(iss.Contains("Seg[1] = '#'") &&
              iss.Contains("Seg[1] = '-'"),
            "ui0637d26: installer leading #/- segment refused");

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
            "ui0637d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0637d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0637d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui0637d26 pin: fa/en 410 keys, placeholder parity");
    }
}
