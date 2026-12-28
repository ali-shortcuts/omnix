using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 07:37 Kabul (base 575ef3f ui0707d26):
//  1. Backlog: Arabic mathematical operators
//     U+1EEF0 (meem+hah+tatweel) / U+1EEF1
//     (hah+dal) have no FormKC fold: Normalize kept
//     the surrogate pair, Tokenize dropped it, so the
//     two operators collided with each other and with
//     no operator. Expand to the constituent letters.
//  2. Backlog currency class: afghani sign U+060B
//     folded nowhere: "100\u060B" graded/routed apart
//     from "100 \u0627\u0641\u063A\u0627\u0646\u06CC" and the collector key dropped
//     it. Expand to the word; other currency signs
//     ($/\u20AC/\u00A3) stay distinct symbols (pinned,
//     never merged into one currency).
//  3. Backlog roots: Arabic-Indic cube/fourth root
//     U+0606/U+0607 kept distinct from \u221B/\u221C in
//     Normalize. Fold to the generic root signs;
//     Arabic ray U+0608 stays a distinct symbol
//     (pinned). Corpus carries 0x of all three.
//  4. Fresh installer: leading '='/'@'/'!'/'%'
//     segment (cmd/batch metacharacters) allowed
//     while space/dot/#/-/+/~ refused; no payload
//     segment starts with any of them.
//  5. Collector taught text: Square sq0csp-,
//     Slack xoxe-, PostHog phc_, Axiom xapt- and
//     Google refresh 1// token shapes stored
//     verbatim (probed None; xoxe.xoxp- already rode
//     the xox[baprs] shape), and unquoted prefixed
//     *_code/*_password/*_passphrase assignments
//     stored verbatim while *_secret/*_token were
//     refused: one prefixed class, digit+letter
//     gated, corpus 0 false positives.
//  6. Collector source: otp/mfa/totp/pin/recovery/
//     backup/device/login key and passkey/webauthn/
//     authenticator/hardware code params and
//     follow/unfollow/block/unblock/mute/unmute/
//     pin/unpin/star/bookmark/vote/subscribe token
//     paths stored verbatim; docs slugs and
//     sort/public key pass.
//  7. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 428 keys, placeholder parity.
internal static class BughuntUi0737d26Tests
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
        check(root != null, "ui0737d26: repo root found");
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

        // 1. Arabic mathematical operators expand.
        string op1 = char.ConvertFromUtf32(0x1EEF0);
        string op2 = char.ConvertFromUtf32(0x1EEF1);
        check(TrainingModes.Normalize("\u062C\u062F\u0648\u0644 " + op1) ==
                  TrainingModes.Normalize("\u062C\u062F\u0648\u0644 \u0645\u062D") &&
              TrainingModes.Normalize("\u062C\u062F\u0648\u0644 " + op2) ==
                  TrainingModes.Normalize("\u062C\u062F\u0648\u0644 \u062D\u062F") &&
              Toks("\u062C\u062F\u0648\u0644 " + op1) ==
                  Toks("\u062C\u062F\u0648\u0644 \u0645\u062D") &&
              Toks("\u062C\u062F\u0648\u0644 " + op2) ==
                  Toks("\u062C\u062F\u0648\u0644 \u062D\u062F") &&
              TrainingModes.Normalize(op1) !=
                  TrainingModes.Normalize(op2),
            "ui0737d26: arabic math operators expand");

        // 2. Afghani sign expands; other currency
        // signs stay distinct symbols (pinned).
        bool currency =
            TrainingModes.Normalize("\u062C\u062F\u0648\u0644 100\u060B") ==
                TrainingModes.Normalize(
                    "\u062C\u062F\u0648\u0644 100 \u0627\u0641\u063A\u0627\u0646\u06CC") &&
            Toks("\u062C\u062F\u0648\u0644 100\u060B") ==
                Toks("\u062C\u062F\u0648\u0644 100 \u0627\u0641\u063A\u0627\u0646\u06CC");
        string[] signs = { "$", "\u20AC", "\u00A3", "\u00A5" };
        for (int i = 0; i < signs.Length; i++)
        {
            if (TrainingModes.Normalize("\u062C\u062F\u0648\u0644 " + signs[i]) !=
                    "\u062C\u062F\u0648\u0644 " + signs[i] ||
                Toks("\u062C\u062F\u0648\u0644 " + signs[i]) != "\u062C\u062F\u0648\u0644")
                currency = false;
            for (int j = i + 1; j < signs.Length; j++)
                if (TrainingModes.Normalize(signs[i]) ==
                    TrainingModes.Normalize(signs[j]))
                    currency = false;
        }
        check(currency,
            "ui0737d26: afghani expands, currency signs distinct");

        // 3. Cube/fourth roots fold; ray stays symbol.
        check(TrainingModes.Normalize("\u062C\u062F\u0648\u0644 \u06068") ==
                  TrainingModes.Normalize("\u062C\u062F\u0648\u0644 \u221B8") &&
              TrainingModes.Normalize("\u062C\u062F\u0648\u0644 \u060716") ==
                  TrainingModes.Normalize("\u062C\u062F\u0648\u0644 \u221C16") &&
              TrainingModes.Normalize("\u062C\u062F\u0648\u0644 \u0608") ==
                  "\u062C\u062F\u0648\u0644 \u0608" &&
              Toks("\u062C\u062F\u0648\u0644 \u0608") == "\u062C\u062F\u0648\u0644",
            "ui0737d26: arabic roots fold, ray pinned");

        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557 && heldOut == 3951,
            "ui0737d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 4. Installer leading cmd/batch metachars.
        check(iss.Contains("Seg[1] = '='") &&
              iss.Contains("Seg[1] = '@'") &&
              iss.Contains("Seg[1] = '!'") &&
              iss.Contains("Seg[1] = '%'"),
            "ui0737d26: installer leading =/@/!/% segment refused");

        // 5./6. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("sq0csp-") &&
              ingest.Contains("xoxe-") &&
              ingest.Contains("phc_") &&
              ingest.Contains("xapt-") &&
              ingest.Contains("1//"),
            "ui0737d26: collector square/slack/posthog/axiom/google-refresh");
        check(ingest.Contains(
                "(?:secret|token|code|password|passphrase|credential|auth|signature|session|cookie|pass|pwd)"),
            "ui0737d26: collector prefixed code/password assignments");
        check(ingest.Contains("'otp_key'") &&
              ingest.Contains("'passkey_code'") &&
              ingest.Contains("follow|unfollow|block"),
            "ui0737d26: collector params/token paths");
        check(ingest.Contains("0x1eef0") &&
              ingest.Contains("0x1eef1") &&
              ingest.Contains("0x060b"),
            "ui0737d26: collector math-operator/afghani parity");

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
              workspace.Contains("Content=\"\u2630\"") &&
              !workspace.Contains("Content=\"OMNIX\"") &&
              !workspace.Contains("Text=\"OMNIX\"") &&
              dark.Contains(
                  "x:Key=\"C.Background\">#000000<"),
            "ui0737d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0737d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0737d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui0737d26 pin: fa/en 428 keys, placeholder parity");
    }
}
