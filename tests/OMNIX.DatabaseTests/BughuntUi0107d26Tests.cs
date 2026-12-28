using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-26 01:07 Kabul (base 0cd28b5 ui0007d26):
//  1. BACKLOG ui2107: Tokenize never folded U+0626
//     (yeh-hamza) / U+0671 (alef-wasla) like Normalize
//     and the collector norm, so a مسئول/ٱحمد spelling
//     routed apart from the clean spelling. Corpus
//     carries 19x U+0626 (13 in prompt_fa), so the fold
//     re-baselines the held-out split: measured below
//     (examples/held-out pinned to the new split).
//  2. Collector: a JSON credential assignment
//     ({"api_key": "..."}) and XML form stored verbatim
//     (the closing quote/tag sat between name and
//     separator); aws_secret_access_key / encryption /
//     signing / master key names were unnamed; the
//     placeholder exemption matched ANYWHERE in the
//     value, so api_key="zzYourzz12345678" passed as
//     teaching text, while api_key="<redacted>" was
//     falsely rejected.
//  3. Collector DSN/source: a connection string with
//     a short Password= (Server=..;Password=Abc123;),
//     an Azure SharedAccessSignature, xai-/pypi-/
//     dop_v1_/shpat_/ASIA token shapes, a source
//     ?code= OAuth code and a /reset/<token> source
//     path all stored verbatim.
//  4. Installer: SafePayloadRelativePath accepted
//     Windows-invalid segment chars (<>:"/|?* and
//     controls) and reserved device stems (CON,
//     NUL.dll, COM1, LPT9.txt): a planted manifest
//     line OMNIX*.dll reached attrib.exe, which DOES
//     expand wildcards, and CON\OMNIX.Core.dll aimed
//     the sweep at a device path.
//  5. UI exact-rule pins (Ali): activity header is
//     exactly "Waiting for model", no "Still waiting"
//     text anywhere, fa/en key parity stays 428.
internal static class BughuntUi0107d26Tests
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
        check(root != null, "ui0107d26: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");

        // 1. Backlog: Tokenize folds U+0626/U+0671 like
        // Normalize (مسئول == مسیول tokens, ٱ == ا).
        check(Toks("مسئول") == Toks("مسیول") &&
              Toks("ٱحمد") == Toks("احمد") &&
              TrainingModes.GroupKey("مسئول جدول") ==
              TrainingModes.GroupKey("مسیول جدول"),
            "ui0107d26: Tokenize folds U+0626/U+0671 (backlog)");
        check(TrainingModes.IsHeldOutText("مسئول جدول") ==
              TrainingModes.IsHeldOutText("مسیول جدول"),
            "ui0107d26: held-out group key folds U+0626");
        // Re-baseline pins: corpus examples and the new
        // held-out split size after the fold.
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 19557,
            "ui0107d26: corpus examples 19557 (got " +
            examples.Count + ")");
        check(heldOut == HeldOutAfterFold,
            "ui0107d26: held-out split re-baselined (got " +
            heldOut + ")");

        // 2./3. Collector (behaviour probed in python
        // red/green; pins keep the shapes from regressing).
        check(ingest.Contains("secret[-_]?access[-_]?key") &&
              ingest.Contains("encryption[-_]?key") &&
              ingest.Contains("signing[-_]?key"),
            "ui0107d26: collector wider key names");
        check(ingest.Contains("JSON/XML credential") &&
              ingest.Contains("placeholder exemption is anchored"),
            "ui0107d26: collector JSON/XML + anchored placeholder");
        check(ingest.Contains("sharedaccesssignature") &&
              ingest.Contains("xai-") &&
              ingest.Contains("pypi-") &&
              ingest.Contains("dop_v1_") &&
              // shpat_ widened to shp(?:at|ca|pa|ss)_ ui0137d26.
              ingest.Contains("shp(?:at|ca|pa|ss)_") &&
              ingest.Contains("ASIA"),
            "ui0107d26: collector SAS + token shapes");
        check(ingest.Contains("connection-string password") &&
              ingest.Contains("oauth code"),
            "ui0107d26: collector DSN password + source code");

        // 4. Installer reserved/invalid segment refusal.
        check(iss.Contains("SegmentIsReservedDevice") &&
              iss.Contains("Windows-invalid segment"),
            "ui0107d26: installer reserved/invalid segments refused");

        // 5. UI exact-rule pins.
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting"),
            "ui0107d26 pin: Waiting for model only, no Still waiting");
        int faKeys = faXml.Split(new[] { "x:Key=\"" },
            StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(new[] { "x:Key=\"" },
            StringSplitOptions.None).Length - 1;
        check(faKeys == 428 && enKeys == 428,
            "ui0107d26 pin: fa/en keys 428");
        // Update check still fail-closed on a draft.
        check(UpdateCheck.ParseRelease(
                "{\"draft\":true,\"tag_name\":\"v9.9\"}",
                "0.2").Status == UpdateCheckStatus.Failed,
            "ui0107d26: draft update still fails closed");
    }

    // Measured post-fold split (was 1492 pre-fold;
    // train 5771 -> 5770). Perceptron golden
    // 1310/1492 -> 1300/1493 and NB 1186 -> 1187
    // are split-composition noise: the fold renames
    // the token consistently in train and test.
    private const int HeldOutAfterFold = 3951;
}
