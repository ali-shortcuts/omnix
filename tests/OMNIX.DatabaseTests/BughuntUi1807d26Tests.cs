using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 18:07 Kabul (base dea4f3c ui1737d26):
//  1. Trainer/collector small-capital Latin
//     (U+1D00-U+1D23, U+A730/A731) + script-g/
//     retroflex-l/lezh folds; corpus 0x, split
//     unchanged.
//  2. Installer: single-character / all-digit
//     segment ('a\\OMNIX.Core.dll',
//     '2026\\OMNIX.Core.dll') allowed while no
//     payload segment has either shape.
//  3. Collector wider password-hash formats
//     (yescrypt/apr1/phpBB/Django/Werkzeug/
//     LDAP-SSHA; generic *_hash still unadded,
//     public checksums pass) + Flutterwave/
//     Mollie-test/Checkout-sandbox/MailerSend/
//     Nomic/mixedbread/Runway shapes and
//     context-gated deepgram/assemblyai/serper
//     hex + exa UUID (bare checksums/UUIDs and
//     slugs pass, corpus 0 false positives).
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 412 keys, placeholder parity.
internal static class BughuntUi1807d26Tests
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
        check(root != null, "ui1807d26: repo root found");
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

        // 1. Small-capital Latin folds.
        check(TrainingModes.Normalize("\u1D00\u1D04\u1D07") == "ace" &&
              TrainingModes.Normalize("\u1D01") == "ae" &&
              TrainingModes.Normalize("\u1D14") == "oe" &&
              TrainingModes.Normalize("\u1D15") == "ou" &&
              TrainingModes.Normalize("\u1D23") == "zh" &&
              TrainingModes.Normalize("\u1D0B\u1D07\u1D22") == "kez" &&
              TrainingModes.Normalize("\uA730\uA731") == "fs" &&
              TrainingModes.Normalize("\u0261o") == "go" &&
              TrainingModes.Normalize("\u026Dine") == "line" &&
              TrainingModes.Normalize("\u026Eine") == "line" &&
              Toks("\u1D0B\u1D07\u1D22") == "kez" &&
              Toks("\u1D01") == "ae",
            "ui1807d26: small-capital latin folds");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui1807d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer single-char/all-digit segment.
        check(iss.Contains(
                "Single-character / all-digit segment") &&
              iss.Contains("(ui1807d26)") &&
              iss.Contains("if Length(Seg) = 1 then exit;") &&
              iss.Contains("if J > Length(Seg) then exit;"),
            "ui1807d26: installer single-char/all-digit segment refused");

        // 3. Collector hash formats + token shapes
        // (behaviour probed in python red/green;
        // pins keep shapes).
        check(ingest.Contains("$y\\$") &&
              ingest.Contains("$apr1") &&
              ingest.Contains("pbkdf2_sha256") &&
              ingest.Contains("scrypt:") &&
              ingest.Contains("SSHA|SHA512"),
            "ui1807d26: collector wider password-hash formats gated");
        check(ingest.Contains("FLWSECK") &&
              ingest.Contains("sk_sbox_") &&
              ingest.Contains("mlsn\\.") &&
              ingest.Contains("mxb_[A-Za-z0-9_-]{16,}") &&
              ingest.Contains("key_[0-9a-f]{40,}") &&
              ingest.Contains("deepgram|assemblyai|serper"),
            "ui1807d26: collector flutterwave/checkout/mailersend/nomic/mixedbread/runway + context hex shapes");

        // 4. UI exact-rule pins + fa/en parity.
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
            "ui1807d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1807d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1807d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui1807d26 pin: fa/en 412 keys, placeholder parity");
    }
}
