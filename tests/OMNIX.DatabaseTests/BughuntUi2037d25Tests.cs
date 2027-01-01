using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 20:37 Kabul (base 2e9014b ui2007d25):
//  1. Update check: strict-JSON scan still let
//     Newtonsoft-lenient numbers (01, 1., -.5, 1e,
//     1e+) and string escapes (\x, \', bad \u)
//     offer a release strict parsers reject.
//  2. Trainer Normalize/Grade: line/para separators,
//     VT/FF/NEL and invisible format chars (VS, ZWSP,
//     WJ, CGJ, invisible operators, tag chars, MVS)
//     graded a correct answer wrong; ß/ss and final
//     sigma spellings differed. Corpus carries none
//     of these chars (checked), so no re-baseline;
//     Tokenize U+0626/U+0671 fold stays backlog
//     (corpus 19x U+0626).
//  3. Collector: unquoted credential assignments,
//     Basic/Cookie headers, URL credentials in taught
//     text, Slack/Discord/SendGrid shapes stored;
//     private-suffix/single-label/underscore/empty-
//     label source hosts stored, uppercase scheme
//     rejected; invisible chars split dedupe key.
//  4. Installer: pending-list saver had no count/
//     size/ASCII cap, so it wrote a list its own
//     loader then refused (retry record lost, bak
//     already dropped by the atomic save).
//     Real signing still needs Ali's stable key.
//  5. UI exact-rule pins (Ali): top row order
//     Chat|Templates|Settings|menu only (About/Learn
//     collapsed), no OMNIX label in pane, black chat
//     background in dark theme.
internal static class BughuntUi2037d25Tests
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

    private static bool Failed(string json)
    {
        return UpdateCheck.ParseRelease(json, "0.2").Status ==
            UpdateCheckStatus.Failed;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui2037d25: repo root found");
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

        // 1. Update check invalid numbers / escapes.
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\",\"n\":01}"),
            "ui2037d25: leading-zero number fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\",\"n\":1.}"),
            "ui2037d25: trailing-dot number fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\",\"n\":-.5}"),
            "ui2037d25: bare-dot fraction fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\",\"n\":1e}"),
            "ui2037d25: empty exponent fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\",\"n\":1e+}"),
            "ui2037d25: sign-only exponent fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\",\"n\":-01}"),
            "ui2037d25: negative leading-zero fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\"," +
                     "\"name\":\"a\\xb\"}"),
            "ui2037d25: invalid escape fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\"," +
                     "\"name\":\"a\\'b\"}"),
            "ui2037d25: single-quote escape fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\"," +
                     "\"name\":\"a\\u12G4b\"}"),
            "ui2037d25: bad unicode escape fails closed");
        check(Failed("{\"draft\":false,\"tag_name\":\"v9.9\"," +
                     "\"name\":\"a\\u12\"}"),
            "ui2037d25: short unicode escape fails closed");
        check(UpdateCheck.ParseRelease(
                "{\"draft\":false,\"tag_name\":\"v0.3\"," +
                "\"n\":-0.5e+10,\"m\":0,\"name\":\"a\\u0041\\/b\"}",
                "0.2").Status == UpdateCheckStatus.UpdateAvailable,
            "ui2037d25: honest numbers/escapes still offered");

        // 2. Trainer Normalize / Grade.
        var ex = new TrainerExercises.Exercise
            { Id = "z", Expected = "preview confirm",
              Negative = "" };
        check(TrainerExercises.Grade(ex, "preview\u2028confirm") &&
              TrainerExercises.Grade(ex, "preview\u2029confirm") &&
              TrainerExercises.Grade(ex, "preview\u000Bconfirm") &&
              TrainerExercises.Grade(ex, "preview\u000Cconfirm") &&
              TrainerExercises.Grade(ex, "preview\u0085confirm"),
            "ui2037d25: Grade folds line separators");
        check(TrainingModes.Normalize("piv\uFE0F ot") ==
              TrainingModes.Normalize("piv ot") &&
              TrainingModes.Normalize("piv\u200Bot") ==
              TrainingModes.Normalize("pivot") &&
              TrainingModes.Normalize("piv\u2060ot") ==
              TrainingModes.Normalize("pivot") &&
              TrainingModes.Normalize("piv\u034Fot") ==
              TrainingModes.Normalize("pivot") &&
              TrainingModes.Normalize("piv\u2061ot") ==
              TrainingModes.Normalize("pivot") &&
              TrainingModes.Normalize("piv\u180Eot") ==
              TrainingModes.Normalize("pivot") &&
              TrainingModes.Normalize("piv\U000E0041ot") ==
              TrainingModes.Normalize("pivot") &&
              TrainingModes.Normalize("piv\U000E0100ot") ==
              TrainingModes.Normalize("pivot"),
            "ui2037d25: Normalize strips invisible format chars");
        check(TrainingModes.Normalize("straße") ==
              TrainingModes.Normalize("STRASSE") &&
              TrainingModes.Normalize("ΟΣ") ==
              TrainingModes.Normalize("ος"),
            "ui2037d25: Normalize folds sharp-s/final sigma");

        // 3. Collector (behaviour probed in python red/green).
        check(ingest.Contains("hooks\\.slack\\.com") &&
              ingest.Contains("SG\\.") &&
              ingest.Contains("(?i:basic|digest)") &&
              ingest.Contains("cookie"),
            "ui2037d25: collector webhook/basic/cookie rejected");
        check(ingest.Contains(".internal") &&
              ingest.Contains(".local") &&
              ingest.Contains("single-label"),
            "ui2037d25: collector private-suffix hosts rejected");
        check(ingest.Contains("\\u200b") &&
              ingest.Contains("0xfe00"),
            "ui2037d25: collector norm strips invisibles");

        // 4. Installer saver caps mirror loader.
        check(iss.Contains("never write a pending list the") &&
              iss.Contains("Lines.Count > 4096"),
            "ui2037d25: pending saver count/size capped");
        check(iss.Contains("signing needs a stable keypair"),
            "ui2037d25: signing backlog note intact");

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
            "ui2037d25 pin: top row Chat|Templates|Settings|menu");
        check(workspace.Contains(
                "x:Name=\"TabAbout\" Visibility=\"Collapsed\"") &&
              workspace.Contains(
                "x:Name=\"TabLearn\" Visibility=\"Collapsed\""),
            "ui2037d25 pin: About/Learn not in top row");
        check(!workspace.Contains("Text=\"OMNIX\"") &&
              !chat.Contains("Text=\"OMNIX\"") &&
              !chat.Contains("Content=\"OMNIX\""),
            "ui2037d25 pin: no OMNIX label in pane");
        check(dark.Contains(
                "<Color x:Key=\"C.Background\">#000000</Color>") &&
              chat.Contains("Background=\"{DynamicResource B.Background}\""),
            "ui2037d25 pin: black chat background (dark)");

        int faKeys = faXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        check(faKeys == 412 && enKeys == 412,
            "ui2037d25: fa/en key parity 412=412");
    }
}
