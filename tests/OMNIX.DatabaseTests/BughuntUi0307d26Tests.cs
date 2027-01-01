using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 03:07 Kabul (base 6a2c926 ui0137d26 salvage):
//  1. Trainer/collector parity: high-hamza alef/waw/yeh
//     (U+0675/U+0676/U+0677), yeh-hamza-above (U+0678)
//     and waw-ring (U+06C4) are the same hamza-
//     variant class as the already-folded U+0624/U+0626,
//     but folded nowhere, so that keyboard spelling
//     routed/graded/deduped apart. Corpus carries 0x:
//     no re-baseline.
//  2. Collector taught text: Fireworks fw_, Voyage pa-,
//     Jina jina_, LangSmith lsv2_, Pinecone pcsk_,
//     PlanetScale pscale_tkn_, Doppler dp.st., Vault
//     hvs., Grafana glsa_, Sentry sntrys_, PostHog phx_,
//     Razorpay rzp_live_/rzp_test_, Square sq0atp-,
//     Docker dckr_pat_ and Mailgun key-<32 hex> shapes
//     stored verbatim (probed None on base).
//  3. Collector source: /confirm/<token>, /invite/
//     <token>, /activate/<token> and /unsubscribe/
//     <token> paths (16+ digit+letter value, same bar
//     as /reset/) and ?phpsessid= stored verbatim;
//     docs /invite/guide still passes.
//  4. Installer: SafePayloadRelativePath accepted a
//     >255-char segment; NTFS caps one component at
//     255, so DeleteFile could never resolve it and
//     the pending retry record aimed at it forever
//     (same class as the reserved-device refusal).
//  5. UI exact-rule pins (Ali): top row Chat|Templates|
//     Settings|menu only, no OMNIX label, black chat
//     background, Waiting for model only, no Still
//     waiting, fa/en 412 keys with no duplicates and
//     identical {n} placeholder sets per key.
internal static class BughuntUi0307d26Tests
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
        check(root != null, "ui0307d26: repo root found");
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

        // 1. High-hamza family folds like U+0624/U+0626.
        check(TrainingModes.Normalize("\u0675حمد") ==
              TrainingModes.Normalize("احمد") &&
              Toks("\u0675حمد") == Toks("احمد"),
            "ui0307d26: alef high-hamza folds to alef");
        check(Toks("جد\u0676ل") == Toks("جدول") &&
              Toks("جد\u06C4ل") == Toks("جدول") &&
              TrainingModes.Normalize("جد\u0676ل") ==
              TrainingModes.Normalize("جدول"),
            "ui0307d26: waw high-hamza/ring fold");
        check(Toks("زندگ\u0677") == Toks("زندگی") &&
              Toks("زندگ\u0678") == Toks("زندگی") &&
              TrainingModes.Normalize("زندگ\u0678") ==
              TrainingModes.Normalize("زندگی"),
            "ui0307d26: yeh high-hamza/hamza-above fold");
        // Tokenize strips U+0674/Quranic marks like
        // Normalize (FormKC high-hamza lands there).
        check(Toks("جد\u0674ول") == Toks("جدول") &&
              Toks("جد\u06D6ول") == Toks("جدول") &&
              Toks("جد\u06DFول") == Toks("جدول"),
            "ui0307d26: Tokenize strips high-hamza/Quranic marks");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0307d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2./3. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("fw_") &&
              ingest.Contains("jina_") &&
              ingest.Contains("lsv2_") &&
              ingest.Contains("pcsk_") &&
              ingest.Contains("pscale_(?:tkn") &&
              ingest.Contains("dckr_pat_") &&
              ingest.Contains("rzp_(?:live|test)_") &&
              ingest.Contains("glsa_") &&
              ingest.Contains("sntrys_"),
            "ui0307d26: collector wider token shapes");
        check(ingest.Contains("confirm|invite") &&
              ingest.Contains("unsubscribe") &&
              ingest.Contains("phpsessid"),
            "ui0307d26: collector confirm/invite paths, phpsessid");
        check(ingest.Contains("\\u0675") &&
              ingest.Contains("\\u0678") &&
              ingest.Contains("\\u06c4"),
            "ui0307d26: collector high-hamza norm parity");

        // 4. Installer segment length cap.
        // Cap tightened to 64 in ui2207d26 (longest
        // known payload segment is 48); >255 still
        // refused by the same check.
        check(iss.Contains("Length(Seg) > 64"),
            "ui0307d26: installer segment >255 refused");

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
            "ui0307d26 pin: top row, no OMNIX label, black bg");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting"),
            "ui0307d26 pin: Waiting for model only");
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
            "ui0307d26 pin: fa/en 412 keys, placeholder parity");
    }
}
