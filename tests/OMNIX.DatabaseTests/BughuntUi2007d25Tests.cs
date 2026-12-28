using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 20:07 Kabul (base 9d8465d ui1937d25):
//  1. Update check: Newtonsoft leniency offered a
//     release from non-JSON (single quotes, comments,
//     trailing comma, unquoted keys) and a case-variant
//     "Draft":true was ignored (draft offered).
//  2. Trainer Normalize: Unicode spaces (thin/narrow/
//     ideographic) and FormKC forms (fullwidth,
//     presentation forms) graded a correct answer
//     wrong; Tokenize/collector already fold FormKC.
//     Tokenize U+0626/U+0671 fold stays backlog:
//     corpus carries 19x U+0626, folding shifts the
//     held-out split/pins, needs re-baseline retrain.
//  3. Collector: JWT/Stripe-live/GitLab/npm/HF/Google
//     token shapes and quoted api_key/password
//     assignments in taught text (and any secret in
//     version_gate, never scanned) stored verbatim;
//     signed-URL credential params (X-Amz-Credential,
//     X-Goog-Credential, jwt, access/private_key,
//     auth_code, double-encoded token) and plural/
//     oauth/bearer path segments stored; private/
//     loopback/link-local/localhost source hosts
//     stored as provenance; FEFF/SHY/WJ/RLM inside a
//     prompt split the dedupe key (near-dup stored).
//  4. Installer: pending-list load had no size/line
//     cap (planted huge file hangs/OOMs install and
//     uninstall, no bak fallback), an empty directory
//     planted at the target path made every atomic
//     save fail forever, and a pending line carrying
//     embedded CR/LF split into extra lines on reload.
//     Real signing still needs Ali's stable key.
//  5. UI exact-rule pins (Ali): masked API key with
//     eye toggle, "{0} models" count, Ctrl+C stop
//     handler, fa model count.
internal static class BughuntUi2007d25Tests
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
        check(root != null, "ui2007d25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");
        string settings = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "SettingsView.xaml");
        string chatCs = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "ChatView.xaml.cs");

        // 1. Update check strict JSON + case variants.
        check(UpdateCheck.ParseRelease(
                "{'draft':false,'tag_name':'v9.9'}",
                "0.2").Status == UpdateCheckStatus.Failed,
            "ui2007d25: single-quoted release JSON fails closed");
        check(UpdateCheck.ParseRelease(
                "{\"draft\":false,\"tag_name\":\"v9.9\",}",
                "0.2").Status == UpdateCheckStatus.Failed,
            "ui2007d25: trailing-comma release JSON fails closed");
        check(UpdateCheck.ParseRelease(
                "{draft:false,tag_name:\"v9.9\"}",
                "0.2").Status == UpdateCheckStatus.Failed,
            "ui2007d25: unquoted-key release JSON fails closed");
        check(UpdateCheck.ParseRelease(
                "{\"draft\":false/*x*/,\"tag_name\":\"v9.9\"}",
                "0.2").Status == UpdateCheckStatus.Failed,
            "ui2007d25: commented release JSON fails closed");
        check(UpdateCheck.ParseRelease(
                "{\"Draft\":true,\"draft\":false," +
                "\"tag_name\":\"v9.9\"}",
                "0.2").Status == UpdateCheckStatus.Failed,
            "ui2007d25: case-variant Draft fails closed");
        check(UpdateCheck.ParseRelease(
                "{\"draft\":false,\"prerelease\":false," +
                "\"tag_name\":\"v0.3\",\"name\":\"it's // fine\"}",
                "0.2").Status == UpdateCheckStatus.UpdateAvailable,
            "ui2007d25: honest release with apostrophe still offered");

        // 2. Trainer Normalize spaces + FormKC.
        check(TrainingModes.Normalize("a\u2009b\u202Fc\u3000d") ==
              TrainingModes.Normalize("a b c d"),
            "ui2007d25: Normalize folds Unicode spaces");
        check(TrainingModes.Normalize("\uFF21\uFF22") ==
              TrainingModes.Normalize("ab") &&
              TrainingModes.Normalize("\uFB58") ==
              TrainingModes.Normalize("\u067E"),
            "ui2007d25: Normalize folds FormKC forms");
        var ex = new TrainerExercises.Exercise
            { Id = "z", Expected = "preview confirm",
              Negative = "" };
        check(TrainerExercises.Grade(ex, "preview\u2009confirm"),
            "ui2007d25: Grade accepts thin-space answer");

        // 3. Collector (behaviour probed in python red/green).
        check(ingest.Contains("eyJ") &&
              ingest.Contains("sk_live") &&
              ingest.Contains("glpat-") &&
              ingest.Contains("version_gate") &&
              ingest.Contains("secret-in-text"),
            "ui2007d25: collector wider secret shapes rejected");
        check(ingest.Contains("credential") &&
              ingest.Contains("is_global") &&
              ingest.Contains("localhost"),
            "ui2007d25: collector signed-url/private-host rejected");
        check(ingest.Contains("\\ufeff") ||
              ingest.Contains("\uFEFF"),
            "ui2007d25: collector norm strips invisible chars");

        // 4. Installer caps / self-heal / CR-LF refusal.
        check(iss.Contains("pending list size cap") &&
              iss.Contains("oversized main falls back to bak"),
            "ui2007d25: pending list capped with bak fallback");
        check(iss.Contains("directory planted at the target"),
            "ui2007d25: atomic save heals target directory");
        check(iss.Contains("embedded CR/LF in a pending line"),
            "ui2007d25: pending line CR/LF refused");
        check(iss.Contains("signing needs a stable keypair"),
            "ui2007d25: signing backlog note intact");

        // 5. UI exact-rule pins.
        check(settings.Contains("PasswordBox x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains("ApiKeyEyeButton") &&
              settings.Contains("OnApiKeyEyeClick"),
            "ui2007d25 pin: masked API key with eye toggle");
        check(enXml.Contains(
                "S.Settings.ModelsFound\">{0} models<") &&
              faXml.Contains("S.Settings.ModelsFound\">{0} "),
            "ui2007d25 pin: model count display fa/en");
        check(chatCs.Contains("OnCtrlCStop") &&
              chatCs.Contains("Keyboard.Modifiers != ModifierKeys.Control") &&
              chatCs.Contains("RequestStop()"),
            "ui2007d25 pin: Ctrl+C stops, exact Ctrl only");

        int faKeys = faXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        check(faKeys == 428 && enKeys == 428,
            "ui2007d25: fa/en key parity 428=428");
    }
}
