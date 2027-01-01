using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 14:37 Kabul (base de70c4d ui1407d26):
//  1. Backlog U+0681 hah-hamza fold verdict: NOT
//     provably safe. Corpus 3x is all in the Pashto
//     word for faculty (DariLexicon); folding to
//     hah merges a distinct Pashto letter and
//     rewrites that word. Pinned distinct instead;
//     corpus/split unchanged, no re-baseline.
//  2. Backlog installer: leading ^ ` $ , [ ] { }
//     segment allowed while space/dot/#/-/+/~,
//     =/@/!/% and (/)/&/; refused; no payload
//     segment starts with any of them (cmd/PowerShell
//     metacharacters and bracket grouping).
//  3. Collector taught text: Doppler dp.st/dp.ct/
//     dp.audit/dp.cli, Trigger.dev tr_prod/tr_dev,
//     Inngest signkey-prod/dev, Neon napi_ and
//     Together tgp_v1_ token shapes stored verbatim
//     (probed None; corpus 0 false positives;
//     sb_publishable_/pk_prod_ public keys pass),
//     and unquoted prefixed *_auth/*_signature/
//     *_session/*_cookie/*_pass/*_pwd assignments
//     stored verbatim while *_secret/*_token/
//     *_code/*_password/*_passphrase/*_credential
//     were refused (digit+letter gated).
//  4. Collector source: saml/oauth/refresh key,
//     auth cookie and join/guest/tracking/register
//     code params and send/resend/forward/rotate/
//     regenerate/escalate/merge/restart/pay/apply/
//     submit/logout/signup token paths stored
//     verbatim; docs slugs and sort/public key
//     and status/error code pass.
//  5. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark) with
//     day/night theme key parity, Waiting for
//     model only, Ctrl+C stop present and no
//     Stop button, no switch-provider dialog
//     text, fa/en 412 keys, placeholder parity.
internal static class BughuntUi1437d26Tests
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
        check(root != null, "ui1407d26: repo root found");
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

        // 1. U+0681 stays a distinct Pashto letter.
        string faculty = "\u067E\u0648\u0647\u0646\u0681\u06CC";
        check(TrainingModes.Normalize(faculty) == faculty &&
              Toks(faculty) == faculty &&
              TrainingModes.Normalize("\u0681") !=
                  TrainingModes.Normalize("\u062D"),
            "ui1437d26: hah-hamza U+0681 pinned distinct");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui1437d26: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer leading metacharacter segments.
        check(iss.Contains("Seg[1] = '^'") &&
              iss.Contains("Seg[1] = '`'") &&
              iss.Contains("Seg[1] = '$'") &&
              iss.Contains("Seg[1] = ','") &&
              iss.Contains("Seg[1] = '['") &&
              iss.Contains("Seg[1] = ']'") &&
              iss.Contains("Seg[1] = '{'") &&
              iss.Contains("Seg[1] = '}'"),
            "ui1437d26: installer leading ^`$,[]{} segment refused");

        // 3./4. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("dp\\.(?:st|ct|audit|cli)") &&
              ingest.Contains("tr_(?:prod|dev)_") &&
              ingest.Contains("signkey-(?:prod|dev)-") &&
              ingest.Contains("napi_") &&
              ingest.Contains("tgp_v1_"),
            "ui1437d26: collector doppler/trigger/inngest/neon/together");
        check(ingest.Contains(
                "(?:secret|token|code|password|passphrase|credential|auth|signature|session|cookie|pass|pwd)"),
            "ui1437d26: collector prefixed auth/signature/session/cookie/pass/pwd assignments");
        check(ingest.Contains("'saml_key'") &&
              ingest.Contains("'oauth_key'") &&
              ingest.Contains("'refresh_key'") &&
              ingest.Contains("'auth_cookie'") &&
              ingest.Contains("'join_code'") &&
              ingest.Contains("'guest_code'") &&
              ingest.Contains("'tracking_code'") &&
              ingest.Contains("'register_code'") &&
              ingest.Contains("send|resend|forward"),
            "ui1437d26: collector params/token paths");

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
            "ui1437d26 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui1437d26 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui1437d26 pin: Waiting for model, Ctrl+C, no Stop/switch");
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
            "ui1437d26 pin: fa/en 412 keys, placeholder parity");
    }
}
