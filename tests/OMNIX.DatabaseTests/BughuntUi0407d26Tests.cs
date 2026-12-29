using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 04:07 Kabul (base c02ae10 ui0307d26):
//  1. Trainer/collector parity: waw-variant letters
//     U+06C5/U+06C6/U+06C8/U+06C9/U+06CA/U+06CB/U+06CF
//     and ae U+06D5 are the same waw/heh-variant class
//     as the already-folded U+06C4/U+06E5/U+06C0, but
//     folded nowhere, so that keyboard spelling
//     routed/graded/deduped apart. Corpus carries 0x:
//     no re-baseline.
//  2. Sajdah mark U+06E9, Arabic signs U+0610-U+061A
//     and Extended-A Quranic marks U+08D3-U+08FF are
//     the same annotation class as the stripped
//     U+06D6-U+06ED/U+08E2, but kept: Normalize graded
//     a correct answer wrong, Tokenize split on
//     U+06E9, collector norm split the dedupe key.
//  3. Collector taught text: Cartesia sk_car_, RunPod
//     rpa_, Neon npg_, Render rnd_, Netlify nfp_,
//     Cloudflare cfut_/cfat_, Fly fo1_/fm1_, GitLab
//     gldt-/glsoat-/glrt-, Atlassian ATATT3xFfGF0,
//     Bitbucket ATBB, Airtable pat<14>.<64 hex>,
//     HubSpot pat-na<digit>-, New Relic NRAK-, Axiom
//     xaat-, Honeycomb hcaik_, PubNub sec-c-, Linear
//     lin_oauth_ and Discord bot-token shapes stored
//     verbatim (probed None on base).
//  4. Collector source: /password-reset/,
//     /email-verification/, /activate-account/,
//     /invitation/, /recover(y)/, /claim/, /redeem/,
//     /share(d)/, /download/, /join/, /register/,
//     /onboarding/, /magic-login/, /login/, /signin/
//     and /confirm-account/ token paths (16+
//     digit+letter value, same bar as /reset/),
//     ;token=/;auth=/;csrf=/;api-key=/;session= path
//     params, and auth_key/activation_key/license_key/
//     ssh_key/cookie_value plus value-gated *_code /
//     magic_link params stored verbatim; docs slugs
//     and sort_key/partition_key/public_key pass.
//  5. Installer: SafePayloadRelativePath capped one
//     segment at 255 but not the whole relative path;
//     a multi-segment line over MAX_PATH once {app}
//     is prepended can never resolve in DeleteFile,
//     so the pending retry record aimed at it forever
//     (same class as the segment cap).
//  6. UI exact-rule pins (Ali): top row Chat|Templates|
//     Settings|menu only, no OMNIX label, black chat
//     background, Waiting for model only, no Still
//     waiting, fa/en 410 keys with no duplicates and
//     identical {n} placeholder sets per key.
internal static class BughuntUi0407d26Tests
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
        check(root != null, "ui0407d26: repo root found");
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

        // 1. Waw-variant letters fold to waw, ae to heh.
        check(Toks("جد\u06C5ل") == Toks("جدول") &&
              Toks("جد\u06C6ل") == Toks("جدول") &&
              Toks("جد\u06C8ل") == Toks("جدول") &&
              Toks("جد\u06C9ل") == Toks("جدول") &&
              TrainingModes.Normalize("جد\u06C6ل") ==
              TrainingModes.Normalize("جدول"),
            "ui0407d26: waw oe/yu variants fold");
        check(Toks("جد\u06CAل") == Toks("جدول") &&
              Toks("جد\u06CBل") == Toks("جدول") &&
              Toks("جد\u06CFل") == Toks("جدول") &&
              TrainingModes.Normalize("جد\u06CFل") ==
              TrainingModes.Normalize("جدول"),
            "ui0407d26: waw two-dots/ve/dot variants fold");
        check(Toks("مدرس\u06D5") == Toks("مدرسه") &&
              TrainingModes.Normalize("مدرس\u06D5") ==
              TrainingModes.Normalize("مدرسه"),
            "ui0407d26: ae folds to heh");

        // 2. Sajdah/Arabic-sign/Extended-A marks strip.
        check(Toks("جد\u06E9ول") == Toks("جدول") &&
              TrainingModes.Normalize("جد\u06E9ول") ==
              TrainingModes.Normalize("جدول"),
            "ui0407d26: sajdah mark strips, never splits");
        check(TrainingModes.Normalize("جد\u0610ول") ==
              TrainingModes.Normalize("جدول") &&
              TrainingModes.Normalize("جد\u0615ول") ==
              TrainingModes.Normalize("جدول") &&
              TrainingModes.Normalize("جد\u061Aول") ==
              TrainingModes.Normalize("جدول"),
            "ui0407d26: Arabic signs U+0610-U+061A strip");
        check(TrainingModes.Normalize("جد\u08D3ول") ==
              TrainingModes.Normalize("جدول") &&
              TrainingModes.Normalize("جد\u08E5ول") ==
              TrainingModes.Normalize("جدول") &&
              TrainingModes.Normalize("جد\u08FFول") ==
              TrainingModes.Normalize("جدول") &&
              Toks("جد\u08E5ول") == Toks("جدول"),
            "ui0407d26: Extended-A Quranic marks strip");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0407d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("sk_car_") &&
              ingest.Contains("rpa_") &&
              ingest.Contains("npg_") &&
              ingest.Contains("rnd_") &&
              ingest.Contains("nfp_") &&
              ingest.Contains("cf(?:ut|at)_") &&
              ingest.Contains("gl(?:dt|soat|rt)-") &&
              ingest.Contains("ATATT3xFfGF0") &&
              ingest.Contains("NRAK-"),
            "ui0407d26: collector wider token shapes A");
        check(ingest.Contains("xaat-") &&
              ingest.Contains("hcaik_") &&
              ingest.Contains("sec-c-") &&
              ingest.Contains("lin_oauth_") &&
              ingest.Contains("pat-") &&
              ingest.Contains("f[om]1_") &&
              ingest.Contains("ATBB"),
            "ui0407d26: collector wider token shapes B");
        check(ingest.Contains("password[-_]reset") &&
              ingest.Contains("invitation") &&
              ingest.Contains("recover") &&
              ingest.Contains("magic[-_]login"),
            "ui0407d26: collector token paths wider");
        check(ingest.Contains("auth_key") &&
              ingest.Contains("license_key") &&
              ingest.Contains("magic_link") &&
              ingest.Contains("cookie_value"),
            "ui0407d26: collector secret params wider");
        check(ingest.Contains("\\u06c6") &&
              ingest.Contains("\\u06cf") &&
              ingest.Contains("\\u06d5") &&
              ingest.Contains("\\u06e9"),
            "ui0407d26: collector waw/ae/sajdah norm parity");

        // 5. Installer whole-path length cap.
        check(iss.Contains("Length(Rel) > 240"),
            "ui0407d26: installer rel path >240 refused");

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
            "ui0407d26 pin: top row, no OMNIX label, black bg");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting"),
            "ui0407d26 pin: Waiting for model only, fa key present");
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
            "ui0407d26 pin: fa/en 410 keys, placeholder parity");
    }
}
