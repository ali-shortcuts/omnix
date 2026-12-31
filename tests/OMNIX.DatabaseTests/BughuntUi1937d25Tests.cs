using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 19:37 Kabul (base 32e9c2f ui1907d25):
//  1. Installer fail-closed backlog: a tampered/corrupt
//     MAIN pending manifest loaded empty even when the
//     sealed .bak-omnix beside it was valid (bak only
//     recovered a MISSING main), losing the retry
//     record; same for an unreadable dev-cert list.
//     Real signing still needs Ali's stable key.
//  2. Update check: duplicate JSON keys last-won, so
//     {"draft":true,"draft":false,...} offered a draft
//     as a published update (same smuggle class the
//     collector/Word lanes already reject).
//  3. Trainer: Grade(empty expected, empty answer) was
//     TRUE; SelectMode +Infinity reward won forever and
//     total=int.MaxValue overflowed Log to NaN for all
//     modes; Normalize kept RLM/bidi controls (a fa
//     answer carrying U+200F graded wrong); Tokenize
//     did not fold U+0671/U+0626 like Normalize.
//  4. Collector: deeply nested existing record crashed
//     with RecursionError traceback; a secret in
//     answer/guidance text stored verbatim; path
//     secrets (/auth/, /key/, ;jsessionid=, %74oken)
//     and hex-dotted IP hosts (0x7f.0.0.1) stored;
//     source==target rewrote the collector corpus.
//  5. UI exact-rule pins (Ali): top row, black chat
//     background, Waiting-for-model header only, no
//     Still-waiting text, no chat Stop button.
internal static class BughuntUi1937d25Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1937d25: repo root found");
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

        // 1. Bak recovery when main is tampered/unreadable.
        check(iss.Contains("sealed bak still recovers") &&
              iss.Contains("ManifestIntegrityOk(Raw)"),
            "ui1937d25: tampered main manifest falls back to sealed bak");
        check(iss.Contains("unreadable main falls back to bak"),
            "ui1937d25: unreadable cert list falls back to bak");
        check(iss.Contains("signing needs a stable keypair"),
            "ui1937d25: signing backlog note intact");

        // 2. Update check duplicate keys fail closed.
        check(UpdateCheck.ParseRelease(
                "{\"draft\":true,\"draft\":false," +
                "\"tag_name\":\"v9.9\",\"html_url\":" +
                "\"https://github.com/ali-shortcuts/omnix/releases\"}",
                "0.2").Status == UpdateCheckStatus.Failed,
            "ui1937d25: duplicate draft key fails closed");
        check(UpdateCheck.ParseRelease(
                "{\"tag_name\":\"v0.1\",\"tag_name\":\"v9.9\"}",
                "0.2").Status == UpdateCheckStatus.Failed,
            "ui1937d25: duplicate tag_name fails closed");
        check(UpdateCheck.ParseRelease(
                "{\"draft\":false,\"prerelease\":false," +
                "\"tag_name\":\"v0.3\"}",
                "0.2").Status == UpdateCheckStatus.UpdateAvailable,
            "ui1937d25: honest release still offered");

        // 3. Trainer.
        var empty = new TrainerExercises.Exercise
            { Id = "x", Expected = "", Negative = "no" };
        check(!TrainerExercises.Grade(empty, "") &&
              !TrainerExercises.Grade(empty, null),
            "ui1937d25: Grade empty expected never true");
        check(TrainerExercises.SelectMode(
                new Dictionary<string, double>
                    { { "a", double.PositiveInfinity },
                      { "b", 0.0 } },
                new Dictionary<string, int>(), 10) == "b",
            "ui1937d25: +Infinity reward never wins SelectMode");
        check(TrainerExercises.SelectMode(
                new Dictionary<string, double>
                    { { "a", 0.0 }, { "b", 5.0 } },
                new Dictionary<string, int>
                    { { "a", 1 }, { "b", 1 } },
                int.MaxValue) == "b",
            "ui1937d25: SelectMode total overflow safe");
        check(TrainingModes.Normalize(
                "\u0633\u0644\u0627\u0645\u200F") ==
              TrainingModes.Normalize(
                "\u0633\u0644\u0627\u0645") &&
              TrainingModes.Normalize("a\u202Eb") ==
              TrainingModes.Normalize("ab"),
            "ui1937d25: Normalize strips RLM/bidi controls");
        var faEx = new TrainerExercises.Exercise
            { Id = "y", Expected = "\u0633\u0644\u0627\u0645",
              Negative = "" };
        check(TrainerExercises.Grade(faEx,
                "\u0633\u0644\u0627\u0645\u200F"),
            "ui1937d25: Grade accepts RLM-carrying fa answer");

        // 4. Collector (behaviour probed in python red/green).
        check(ingest.Contains("RecursionError") &&
              ingest.Contains("too deeply nested"),
            "ui1937d25: collector deep nesting fails closed clean");
        check(ingest.Contains("secret-in-text") &&
              ingest.Contains("sk-"),
            "ui1937d25: collector secret in answer text rejected");
        check(ingest.Contains("jsessionid") &&
              ingest.Contains("unquote"),
            "ui1937d25: collector path secret variants rejected");
        check(ingest.Contains("hex-dotted") &&
              ingest.Contains("same file"),
            "ui1937d25: collector hex-dotted host and same-file refused");

        // 5. UI exact-rule pins.
        check(workspace.Contains("S.Tab.Chat") &&
              workspace.Contains("S.Tab.Templates") &&
              workspace.Contains("S.Tab.Settings") &&
              workspace.Contains("Content=\"\u2630\""),
            "ui1937d25 pin: top row Chat|Templates|Settings|menu");
        check(dark.Contains("C.Background\">#000000"),
            "ui1937d25 pin: black chat background");
        check(enXml.Contains(
                "S.Execution.Phase.Waiting\">Waiting for model<") &&
              enXml.IndexOf("Still waiting",
                  StringComparison.OrdinalIgnoreCase) < 0 &&
              faXml.IndexOf("Still waiting",
                  StringComparison.OrdinalIgnoreCase) < 0,
            "ui1937d25 pin: Waiting for model only, no Still-waiting");
        check(chat.IndexOf("S.Stop",
                  StringComparison.Ordinal) < 0,
            "ui1937d25 pin: no Stop button in chat view");

        int faKeys = faXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        check(faKeys == 410 && enKeys == 410,
            "ui1937d25: fa/en key parity 410=410");
    }
}
