using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 01:37 Kabul (base 2150910 ui0107d26):
//  Backlog: ui2307 is already merged/registered (ancestor
//  103369d) -- nothing unique left to take. The stale
//  ui1237dec25 pin "for Part := 1 to 16 do" matches 0 on
//  base: the installer loop is 1 to 64 since ui1807d25,
//  so the pin is corrected there to the real contract.
//  Real installer signing still needs Ali's stable key.
//  1. Trainer/collector parity: heh-goal (U+06C1/U+06C2),
//     teh-marbuta-goal (U+06C3), yeh-barree-hamza (U+06D3),
//     yeh-tail/small-v/e (U+06CD/U+06CE/U+06D0), swash/
//     ring kaf (U+06AA/U+06AB) and small waw/yeh
//     (U+06E5/U+06E6) folded nowhere, so an Urdu/Pashto
//     keyboard spelling routed/graded/deduped apart from
//     the Persian spelling. Ayah markers (U+06DD end of
//     ayah, U+06DE rub el hizb, U+08E2 disputed end)
//     split Tokenize words while Normalize stripped
//     U+08E2 and kept the other two. Corpus carries 0x
//     all of these: no re-baseline.
//  2. Collector taught text: Shopify shpca/shppa/shpss
//     (only shpat was named), Groq gsk_, Replicate r8_,
//     Tavily tvly-, Linear lin_api_, Notion ntn_,
//     Supabase sbp_, Slack xapp-, Figma figd_, Resend
//     re_, Telegram bot and Twilio SK token shapes, and
//     Azure SAS sig= / AWS X-Amz-Signature= / GCP
//     X-Goog-Signature= presigned URLs stored verbatim
//     (the source side already rejected sig=).
//  3. Collector placeholders: insert-/replace-/sample-/
//     dummy-/todo- anchored teaching values were falsely
//     rejected as secrets (your-/example- already pass,
//     case-insensitively); zzYourzz stays rejected.
//  4. Collector source: ?authorization= and consumer/
//     signing/encryption/master key params, and compound
//     /auth-token/<v> /refresh-token/<v> /client-secret/
//     <v> /session-token/<v> paths stored verbatim;
//     docs sort_key/partition_key and /token-guide-2026
//     /key-concepts/ slugs still pass.
//  5. Installer: SegmentIsReservedDevice missed the
//     device stems the C# side already refuses --
//     CONIN$/CONOUT$/CLOCK$, COM0/LPT0, superscript
//     COM/LPT (U+00B9/B2/B3) and the spaced stem
//     "CON .txt" Win32 resolves to the CON device.
//  6. UI exact-rule pins (Ali): top row Chat|Templates|
//     Settings|menu only (About/Learn collapsed), no
//     OMNIX label in the header, dark background black,
//     activity header only "Waiting for model", no
//     "Still waiting" text, fa/en keys 410.
internal static class BughuntUi0137d26Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0137d26: repo root found");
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

        // 1. Trainer folds: heh-goal family, yeh family,
        // kaf family, small waw/yeh -- Normalize and
        // Tokenize agree with the Persian spelling.
        check(TrainingModes.Normalize("مدر\u06C1") ==
              TrainingModes.Normalize("مدره") &&
              TrainingModes.Normalize("مدر\u06C2") ==
              TrainingModes.Normalize("مدره") &&
              TrainingModes.Normalize("مدر\u06C3") ==
              TrainingModes.Normalize("مدره") &&
              Toks("مدر\u06C1") == Toks("مدره"),
            "ui0137d26: heh-goal family folds to heh");
        check(Toks("زندگ\u06D3") == Toks("زندگی") &&
              Toks("زندگ\u06CD") == Toks("زندگی") &&
              Toks("زندگ\u06CE") == Toks("زندگی") &&
              Toks("زندگ\u06D0") == Toks("زندگی") &&
              TrainingModes.Normalize("زندگ\u06D3") ==
              TrainingModes.Normalize("زندگی"),
            "ui0137d26: yeh-barree/tail/small-v/e fold to yeh");
        check(Toks("\u06AAتاب") == Toks("کتاب") &&
              Toks("\u06ABتاب") == Toks("کتاب") &&
              TrainingModes.Normalize("\u06AAتاب") ==
              TrainingModes.Normalize("کتاب"),
            "ui0137d26: swash/ring kaf fold to kaf");
        check(Toks("جد\u06E5ل") == Toks("جدول") &&
              Toks("زندگ\u06E6") == Toks("زندگی"),
            "ui0137d26: small waw/yeh fold");
        // Ayah markers strip-join in both, never split.
        check(Toks("جدول\u06DDچیست") == Toks("جدولچیست") &&
              Toks("جدول\u06DEچیست") == Toks("جدولچیست") &&
              Toks("جدول\u08E2چیست") == Toks("جدولچیست") &&
              TrainingModes.Normalize("جدول\u06DDچیست") ==
              TrainingModes.Normalize("جدولچیست") &&
              TrainingModes.Normalize("جدول\u06DEچیست") ==
              TrainingModes.Normalize("جدولچیست"),
            "ui0137d26: ayah markers strip-join parity");
        // Corpus carries none of these: split unchanged.
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0137d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2./3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("shp(?:at|ca|pa|ss)") &&
              ingest.Contains("gsk_") &&
              ingest.Contains("tvly-") &&
              ingest.Contains("lin_api_") &&
              ingest.Contains("sbp_") &&
              ingest.Contains("xapp-") &&
              ingest.Contains("figd_"),
            "ui0137d26: collector wider token shapes");
        check(ingest.Contains("X-Amz-Signature") &&
              ingest.Contains("X-Goog-Signature") &&
              ingest.Contains("[?&]sig="),
            "ui0137d26: collector SAS/presigned signatures");
        check(ingest.Contains("insert[-_ ]") &&
              ingest.Contains("replace[-_ ]") &&
              ingest.Contains("sample[-_ ]") &&
              ingest.Contains("dummy[-_ ]"),
            "ui0137d26: collector anchored placeholders pass");
        check(ingest.Contains("'authorization'") &&
              ingest.Contains("consumer[-_]?key") &&
              ingest.Contains("compound token/secret path"),
            "ui0137d26: collector source params/paths wider");

        // 5. Installer reserved-device parity with C#.
        check(iss.Contains("CONIN$") &&
              iss.Contains("CONOUT$") &&
              iss.Contains("CLOCK$") &&
              iss.Contains("Trim(Stem)") &&
              iss.Contains("$B9"),
            "ui0137d26: installer device stems parity");

        // 6. UI exact-rule pins.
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
              workspace.Contains(
                  "x:Name=\"TabAbout\" Visibility=\"Collapsed\"") &&
              workspace.Contains(
                  "x:Name=\"TabLearn\" Visibility=\"Collapsed\""),
            "ui0137d26 pin: top row Chat|Templates|Settings|menu");
        check(!workspace.Contains("Content=\"OMNIX\"") &&
              !workspace.Contains("Text=\"OMNIX\"") &&
              dark.Contains(
                  "x:Key=\"C.Background\">#000000<"),
            "ui0137d26 pin: no OMNIX label, black chat bg");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting"),
            "ui0137d26 pin: Waiting for model only");
        int faKeys = faXml.Split(new[] { "x:Key=\"" },
            StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(new[] { "x:Key=\"" },
            StringSplitOptions.None).Length - 1;
        check(faKeys == 410 && enKeys == 410 &&
              faXml.Contains("x:Key=\"S.Tab.Chat\">گفت‌وگو<") &&
              enXml.Contains("x:Key=\"S.Tab.Chat\">Chat<"),
            "ui0137d26 pin: fa/en keys 410, tab words localized");
    }
}
