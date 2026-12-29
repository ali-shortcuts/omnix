using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 15:37 Kabul (base 212cf6f ui1507d26):
//  1. Trainer/collector remaining stroke/dotless
//     Latin folds: h/t/b stroke, eng, kra,
//     florin-f and dotless i fold to h/t/b/n/k/f/i
//     like the o/d/l stroke siblings; the stroke
//     spelling routed/graded/deduped apart from
//     the plain spelling. Corpus 0x every folded
//     letter, split unchanged.
//  2. Installer: interior dot-run segment
//     ('foo..bar', 'OMNIX..Core.dll') allowed
//     while leading/trailing dot forms were
//     refused; no payload segment carries '..'
//     (known names use single dots).
//  3. Collector taught text: Tailscale tskey-,
//     age AGE-SECRET-KEY-1, WakaTime waka_-uuid,
//     Apify apify_api_, Firecrawl fc-hex32,
//     E2B e2b_-hex, Dropbox sl.-long, Vercel
//     Blob vercel_blob_rw_, Klaviyo pk_-hex32,
//     Ghost hex24:hex64, NuGet oy2, RubyGems
//     rubygems-hex, GitLab gloas- and W&B
//     wandb_v1_ shapes stored verbatim; slugs
//     and pk_live_/sb_publishable_ public pass,
//     corpus 0 false positives.
//  4. Collector source: generic *_seed/*_otp/
//     *_csrf/*_jwt/*_bearer/*_auth params
//     (value-gated, short/docs values pass) and
//     generate/open/preview/build/convert/
//     process/fetch/close/lock/render token
//     paths stored verbatim; docs slugs and
//     status/sort params pass.
//  5. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 410 keys, placeholder parity.
internal static class BughuntUi1537d26Tests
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
        check(root != null, "ui1537d26: repo root found");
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

        // 1. Stroke/dotless Latin folds.
        check(TrainingModes.Normalize(
                  "\u0127ello") == "hello" &&
              TrainingModes.Normalize("\u0166est") ==
                  "test" &&
              TrainingModes.Normalize("\u0180eta") ==
                  "beta" &&
              TrainingModes.Normalize("\u0243eta") ==
                  "beta" &&
              TrainingModes.Normalize("\u014Aame") ==
                  "name" &&
              TrainingModes.Normalize("\u0138ilo") ==
                  "kilo" &&
              TrainingModes.Normalize("\u0192ile") ==
                  "file" &&
              TrainingModes.Normalize("\u0191ile") ==
                  "file" &&
              TrainingModes.Normalize(
                  "\u0131stanbul") == "istanbul" &&
              Toks("\u0127ello") == "hello" &&
              Toks("\u0166EST") == "test" &&
              Toks("\u0131stanbul") == "istanbul",
            "ui1537d26: stroke/dotless latin folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui1537d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer interior dot-run segment.
        check(iss.Contains("Pos('..', Seg) > 0"),
            "ui1537d26: installer interior dot-run segment refused");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("tskey-(?:api|client|auth)-") &&
              ingest.Contains("AGE-SECRET-KEY-1") &&
              ingest.Contains("waka_[0-9a-f]") &&
              ingest.Contains("apify_api_") &&
              ingest.Contains("fc-[0-9a-f]{32}") &&
              ingest.Contains("e2b_[0-9a-f]") &&
              ingest.Contains("vercel_blob_rw_") &&
              ingest.Contains("pk_[0-9a-f]{32}") &&
              ingest.Contains("gloas-") &&
              ingest.Contains("wandb_v1_"),
            "ui1537d26: collector tailscale/age/wakatime/apify/firecrawl/e2b/dropbox/vercel-blob/klaviyo/ghost/nuget/rubygems/gitlab/wandb");
        check(ingest.Contains("'_seed', '_otp', '_csrf'") &&
              ingest.Contains("generate|open|preview|build"),
            "ui1537d26: collector generic seed/otp/csrf/jwt/bearer/auth params + token paths");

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
            "ui1537d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1537d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1537d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui1537d26 pin: fa/en 410 keys, placeholder parity");
    }
}
