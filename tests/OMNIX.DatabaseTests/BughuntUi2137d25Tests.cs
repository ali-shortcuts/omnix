using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 21:37 Kabul (base b88a24a ui2037d25):
//  1. Trainer Tokenize diverged from Normalize: RLM/
//     LRM/ALM/bidi controls split one word into two
//     tokens, sharp-s/final-sigma/dotted-I spellings
//     tokenized differently from the clean spelling,
//     and a lone surrogate threw out of Tokenize
//     (Normalize already kept raw text). Normalize
//     also missed heh-hamza/bari-ye/heh-do/alef-wavy
//     folds, Quranic marks and dotted I. Corpus
//     carries none of these chars (checked), so no
//     re-baseline; Tokenize U+0626/U+0671 fold stays
//     backlog (corpus 19x U+0626, needs retrain
//     re-baseline, reported not forced).
//  2. Update check: a 1e999 field overflowed to
//     Infinity and still offered the release; date-
//     looking strings were reinterpreted as dates.
//  3. Collector: secret_key/auth_token/refresh_token/
//     private_key/token assignments, non-http URL
//     credentials (mongodb/postgres), Azure
//     AccountKey / connection-string Pwd, and
//     pwd/pass/private query + pwd/cookie/jwt path
//     secrets stored verbatim; norm missed the same
//     Arabic folds + dotted I as the trainer.
//  4. Installer: SavePayloadManifest sealed control
//     chars (tab/DEL/other C0) its loader/Windows
//     path rules reject -- the pending-list saver
//     already refused them. Real signing still
//     needs Ali's stable key.
//  5. UI exact-rule pins (Ali): top row
//     Chat|Templates|Settings|menu only, no OMNIX
//     label, black chat background; fa/en key SET
//     and placeholder parity (count parity alone
//     let a renamed key pass), no duplicate keys.
internal static class BughuntUi2137d25Tests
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
        check(root != null, "ui2137d25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");
        string workspace = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "WorkspaceView.xaml");
        string chat = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "ChatView.xaml");
        string dark = Read(root, "src", "OMNIX.Core",
            "Theming", "Themes", "Dark.xaml");

        // 1. Trainer Tokenize/Normalize parity.
        check(Toks("piv\u200Fot") == "pivot" &&
              Toks("piv\u200Eot") == "pivot" &&
              Toks("piv\u061Cot") == "pivot" &&
              Toks("piv\u202Aot") == "pivot" &&
              Toks("piv\u2066ot") == "pivot",
            "ui2137d25: Tokenize strips RLM/LRM/ALM/bidi");
        check(Toks("straße") == Toks("STRASSE") &&
              Toks("ΟΣ") == Toks("ος") &&
              Toks("İSTANBUL") == Toks("istanbul"),
            "ui2137d25: Tokenize folds sharp-s/sigma/dotted-I");
        bool threw = false;
        string lone = "";
        try { lone = Toks("pivot \uD800 table"); }
        catch { threw = true; }
        check(!threw && lone == "pivot|table",
            "ui2137d25: Tokenize lone surrogate never throws");
        check(TrainingModes.Normalize("خانه\u06C0") ==
              TrainingModes.Normalize("خانهه") &&
              TrainingModes.Normalize("بڑ\u06D2") ==
              TrainingModes.Normalize("بڑی") &&
              TrainingModes.Normalize("و\u06BE") ==
              TrainingModes.Normalize("وه") &&
              TrainingModes.Normalize("\u0672حمد") ==
              TrainingModes.Normalize("احمد") &&
              TrainingModes.Normalize("\u0673حمد") ==
              TrainingModes.Normalize("احمد"),
            "ui2137d25: Normalize folds heh/bari-ye/alef-wavy");
        check(TrainingModes.Normalize("کتاب\u06D6") ==
              TrainingModes.Normalize("کتاب") &&
              TrainingModes.Normalize("کتاب\u06DF") ==
              TrainingModes.Normalize("کتاب") &&
              TrainingModes.Normalize("İSTANBUL") ==
              TrainingModes.Normalize("istanbul"),
            "ui2137d25: Normalize strips Quranic marks, dotted-I");
        check(Toks("خانه\u06C0") == Toks("خانهه") &&
              Toks("\u0672حمد") == Toks("احمد"),
            "ui2137d25: Tokenize folds heh-hamza/alef-wavy");

        // 2. Update check overflow / date reinterpretation.
        check(UpdateCheck.ParseRelease(
                "{\"draft\":false,\"tag_name\":\"v9.9\"," +
                "\"n\":1e999}", "0.2").Status ==
              UpdateCheckStatus.Failed,
            "ui2137d25: overflowing number fails closed");
        check(UpdateCheck.ParseRelease(
                "{\"draft\":false,\"tag_name\":\"v0.3\"," +
                "\"created_at\":\"2026-12-25T00:00:00Z\"," +
                "\"id\":1234567890123}", "0.2").Status ==
              UpdateCheckStatus.UpdateAvailable,
            "ui2137d25: honest date/id fields still offered");
        var deep = new System.Text.StringBuilder(
            "{\"draft\":false,\"tag_name\":\"v9.9\",\"a\":");
        for (int i = 0; i < 5000; i++) deep.Append('[');
        for (int i = 0; i < 5000; i++) deep.Append(']');
        deep.Append('}');
        check(UpdateCheck.ParseRelease(deep.ToString(), "0.2")
                .Status == UpdateCheckStatus.Failed,
            "ui2137d25: deep nesting fails closed, no crash");

        // 3. Collector (behaviour probed in python red/green).
        check(ingest.Contains("auth[-_]?token") &&
              ingest.Contains("secret[-_]?key") &&
              ingest.Contains("accountkey"),
            "ui2137d25: collector assignment/conn-string secrets");
        check(ingest.Contains("[a-z][a-z0-9+.-]*://"),
            "ui2137d25: collector any-scheme URL credentials");
        check(ingest.Contains("Quoted placeholders are teaching"),
            "ui2137d25: collector quoted placeholder passes");
        check(ingest.Contains("'pwd'") &&
              ingest.Contains("pwd|pass|cookie|jwt"),
            "ui2137d25: collector pwd/pass/cookie/jwt source secrets");

        // 4. Installer manifest saver control-char refusal.
        check(iss.Contains(
                "control character in a manifest line") &&
              iss.Contains("signing needs a stable keypair"),
            "ui2137d25: manifest saver refuses control chars");

        // 5. UI exact-rule pins.
        int iChat = workspace.IndexOf("x:Name=\"TabChat\"",
            StringComparison.Ordinal);
        int iTemplates = workspace.IndexOf(
            "x:Name=\"TemplatesButton\"", StringComparison.Ordinal);
        int iSettings = workspace.IndexOf("x:Name=\"TabSettings\"",
            StringComparison.Ordinal);
        int iMenu = workspace.IndexOf(
            "x:Name=\"WorkspaceMenuButton\"", StringComparison.Ordinal);
        check(0 <= iChat && iChat < iTemplates &&
              iTemplates < iSettings && iSettings < iMenu &&
              workspace.Contains("Content=\"☰\""),
            "ui2137d25 pin: top row Chat|Templates|Settings|menu");
        check(!workspace.Contains("Text=\"OMNIX\"") &&
              !chat.Contains("Text=\"OMNIX\"") &&
              !chat.Contains("Content=\"OMNIX\""),
            "ui2137d25 pin: no OMNIX label in pane");
        check(dark.Contains(
                "<Color x:Key=\"C.Background\">#000000</Color>") &&
              chat.Contains("Background=\"{DynamicResource B.Background}\""),
            "ui2137d25 pin: black chat background (dark)");

        // fa/en key SET + placeholder parity, no duplicates:
        // count parity alone let a renamed fa key pass while
        // the pane fell back to English for that string.
        var fa = Entries(faXml);
        var en = Entries(enXml);
        bool setsEqual = fa.Count == en.Count;
        bool placeholdersEqual = true;
        bool noEmpty = true;
        foreach (var kv in fa)
        {
            string enValue;
            if (!en.TryGetValue(kv.Key, out enValue))
            { setsEqual = false; continue; }
            if (Placeholders(kv.Value) != Placeholders(enValue))
                placeholdersEqual = false;
            if (kv.Value.Trim().Length == 0 ||
                enValue.Trim().Length == 0)
                noEmpty = false;
        }
        check(setsEqual && fa.Count == 428,
            "ui2137d25: fa/en key set parity 428");
        check(placeholdersEqual && noEmpty,
            "ui2137d25: fa/en placeholder parity, none empty");
        check(KeyCount(faXml) == fa.Count &&
              KeyCount(enXml) == en.Count,
            "ui2137d25: no duplicate fa/en keys");
    }

    private static Dictionary<string, string> Entries(string xml)
    {
        var map = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(xml,
            "x:Key=\"([^\"]+)\"[^>]*>(.*?)</sys:String>",
            RegexOptions.Singleline))
            map[m.Groups[1].Value] = m.Groups[2].Value;
        return map;
    }

    private static int KeyCount(string xml)
    {
        return xml.Split(new[] { "x:Key=\"" },
            StringSplitOptions.None).Length - 1;
    }

    private static string Placeholders(string value)
    {
        var found = new List<string>();
        foreach (Match m in Regex.Matches(value, "\\{\\d+[^}]*\\}"))
            found.Add(m.Value);
        found.Sort(StringComparer.Ordinal);
        return string.Join(",", found);
    }
}
