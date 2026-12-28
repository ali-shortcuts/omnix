using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Storage;
using OMNIX.Core.Ui;

// Lane UI/installer/trainer bug hunt 2026-12-25 14:07 Kabul
// (base b9a6df4). Backlog first, then fresh:
//  1. Trainer empty-corpus/NaN-weight API: Centroid/Logistic
//     Predict before Train threw NullReferenceException;
//     Vectorizer/TfIdfIndex null corpus threw; null example
//     or null skill threw; a NaN/Infinity example weight
//     poisoned every score of Centroid, NaiveBayes,
//     MarginPerceptron and Logistic (Predict returned null
//     for the whole model); NaN learning rate / label
//     smoothing did the same to Logistic; a NaN Prior
//     poisoned Centroid; OutcomeWeights.Choose returned
//     null when any candidate score was NaN.
//  2. Unsigned tampered manifest with identity + user txt:
//     identity entries are copyable text, so a planted
//     previous manifest listing "notes.txt"/"data.json"/
//     "run.bat"/"mine.ps1"/"plugin.dll" still passed the
//     payload-extension gate and the orphan/targeted sweep
//     deleted the user's file. Only payload-shaped NAMES
//     (OMNIX* or the exact shipped helper/dependency
//     names) may be swept; package.ps1 fails loudly if a
//     future staged file is not sweep-shaped.
//  3. 8.3 vs long-form path compare: PreviousInstallDir-
//     Conflict compared the registry InstallLocation
//     textually, so the same folder recorded as
//     C:\Users\ALI~1\... refused its own long-form upgrade
//     as a "different folder"; DocKeySanitizer hashed the
//     8.3 document path apart from its long form. Both now
//     resolve through GetLongPathNameW on Windows (the
//     document must exist, which an open document does);
//     off Windows / missing path stays lexical, pinned.
//  4. Fresh: UpdateCheck.ParseRelease threw Argument-
//     Exception on a non-string tag_name/html_url, accepted
//     draft:"true" (string) as a published release, and
//     trusted https://github.com:8443/.../releasesXYZ as
//     the release page. Malformed network JSON must fail
//     closed, never crash the About page.
//  5. TrainAll dominant time: profiled this cycle --
//     Logistic Train was the dominant lane (53-56s wall
//     for one 8-epoch train, 20 epochs across modes
//     12/35/37; centroid fit 0.7s, predict 1.8-3.5s).
//     Dense interned arrays cut it to 7.8s wall with the
//     identical held-out correct count (1242/1492).
internal static class BughuntUi1407Dec25Tests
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

    private static TrainingModesMax.Ex Ex(
        string id, string text, string skill, double weight = 1.0)
    {
        return new TrainingModesMax.Ex
        {
            Id = id, Text = text, Fa = "", En = text, Name = "",
            Skill = skill, Tool = "", Kind = "", Host = "any",
            Weight = weight,
        };
    }

    private static TrainingModes.Example Mx(
        string id, string text, string skill, double weight = 1.0)
    {
        return new TrainingModes.Example
        {
            Id = id, Text = text, Skill = skill, Tool = "",
            Kind = "", Host = "any", Weight = weight,
        };
    }

    private static bool Finite(Dictionary<string, double> scores)
    {
        return scores.Values.All(
            v => !double.IsNaN(v) && !double.IsInfinity(v));
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1407dec25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string pkg = Read(root, "build", "package.ps1");

        // 1. Trainer empty / null / NaN API.
        var empty = new List<TrainingModesMax.Ex>();
        var centroid = new TrainingModesMax.Centroid();
        check(centroid.Predict("hello") == null &&
              centroid.Scores("hello").Count == 0,
            "ui1407dec25: centroid predict before train is null");
        centroid.Train(null, null);
        check(centroid.Predict("hello") == null,
            "ui1407dec25: centroid null train is empty model");
        var logistic = new TrainingModesMax.Logistic();
        check(logistic.Predict("hello") == null &&
              logistic.Scores("hello").Count == 0,
            "ui1407dec25: logistic predict before train is null");
        logistic.Train(null, 2, 0.2, 0.0, false);
        check(logistic.Predict("hello") == null,
            "ui1407dec25: logistic null train is empty model");
        check(new TrainingModesMax.Vectorizer(null, false)
                  .Vec("x").Count == 0,
            "ui1407dec25: vectorizer null corpus is empty");
        var tfidf = new TrainingModes.TfIdfIndex(null);
        check(tfidf.Count == 0 && tfidf.Rank("x", 5).Count == 0,
            "ui1407dec25: tfidf null corpus is empty");

        var mixed = new List<TrainingModesMax.Ex>
        {
            null,
            Ex("1", "alpha beta", null),
            Ex("2", "gamma delta", "b"),
            Ex("3", "alpha beta", "a", double.NaN),
            Ex("4", "epsilon zeta", "c", double.PositiveInfinity),
        };
        var c2 = new TrainingModesMax.Centroid();
        c2.Train(mixed, new TrainingModesMax.Vectorizer(mixed, false));
        check(c2.Predict("gamma") == "b" &&
              Finite(c2.Scores("alpha")) &&
              Finite(c2.Scores("epsilon")),
            "ui1407dec25: centroid null/NaN rows do not poison");
        c2.Prior = new Dictionary<string, double>
        {
            { "b", double.NaN }, { "ghost", double.PositiveInfinity },
        };
        check(c2.Predict("gamma") == "b" &&
              Finite(c2.Scores("gamma")),
            "ui1407dec25: centroid NaN prior ignored");

        var l2 = new TrainingModesMax.Logistic();
        l2.Train(mixed, 3, double.NaN, double.NaN, false);
        check(Finite(l2.Scores("gamma")),
            "ui1407dec25: logistic NaN lr/smoothing finite");
        var l3 = new TrainingModesMax.Logistic();
        var clean = new List<TrainingModesMax.Ex>
        {
            Ex("1", "alpha beta", "a"), Ex("2", "gamma delta", "b"),
            Ex("3", "alpha gamma", "a"), Ex("4", "delta beta", "b"),
        };
        // Infinite lr saturates at the clamp bound and
        // still trains; smoothing past 1 clamps to the
        // uniform target (no gradient, finite abstention).
        l3.Train(clean, 8, double.PositiveInfinity, 0.0, false);
        var l5 = new TrainingModesMax.Logistic();
        l5.Train(clean, 8, 0.2, 5.0, false);
        check(Finite(l3.Scores("alpha")) &&
              l3.Predict("alpha") != null &&
              Finite(l5.Scores("alpha")),
            "ui1407dec25: logistic infinite lr clamped finite");

        var nb = new TrainingModes.NaiveBayes();
        nb.Train(new List<TrainingModes.Example>
        {
            null, Mx("1", "alpha beta", "a", double.NaN),
            Mx("2", "gamma delta", "b"),
            Mx("3", "epsilon zeta", "c", -2.0),
        });
        check(nb.Predict("gamma") == "b" &&
              Finite(nb.Scores("alpha")) &&
              Finite(nb.ComplementScores("alpha")),
            "ui1407dec25: naive bayes NaN/negative weight finite");
        nb.Train(null);
        check(nb.Predict("gamma") == "b",
            "ui1407dec25: naive bayes null train keeps model");

        var mp = new TrainingModes.MarginPerceptron();
        mp.Train(new List<TrainingModes.Example>
        {
            null, Mx("1", "alpha beta", "a", double.NaN),
            Mx("2", "gamma delta", "b"),
            Mx("3", "gamma epsilon", "b"),
        }, 3);
        check(mp.Predict("gamma") == "b" &&
              Finite(mp.Scores("alpha", true)),
            "ui1407dec25: perceptron NaN weight does not poison");
        mp.Train(null, 3);
        check(mp.Predict("gamma") == "b",
            "ui1407dec25: perceptron null train keeps model");

        var l4 = new TrainingModesMax.Logistic();
        l4.Train(clean, 3, 0.2, 0.0, true);
        check(l4.Snapshots.Count == 3 &&
              l4.Snapshots.All(snap => snap.Count == 2) &&
              Finite(l4.Scores("alpha")),
            "ui1407dec25: logistic dense snapshots materialize");

        var outcome = new TrainingModes.OutcomeWeights();
        check(outcome.Choose(new Dictionary<string, double>
              {
                  { "a", double.NaN }, { "b", 1.0 },
                  { "c", double.PositiveInfinity },
              }) == "b" &&
              outcome.Choose(null) == null &&
              outcome.Choose(new Dictionary<string, double>()) == null,
            "ui1407dec25: outcome choose ignores non-finite");

        // 2. Tampered manifest: payload-shaped names only.
        check(iss.Contains("function PayloadNameAllowed") &&
              iss.Contains("not PayloadNameAllowed(OrphanName)") &&
              iss.Contains("not PayloadNameAllowed(Name)") &&
              !iss.Contains("PayloadExtensionAllowed"),
            "ui1407dec25: sweep needs payload-shaped name");
        check(iss.Contains("'readme-first.txt'") &&
              iss.Contains("'newtonsoft.json.dll'") &&
              iss.Contains("'office-registration-maintenance.ps1'") &&
              iss.Contains("Copy(BaseName, 1, 5) = 'omnix'"),
            "ui1407dec25: shipped payload names stay sweepable");
        check(pkg.Contains("PAYLOAD_SWEEP_NAME_GUARD"),
            "ui1407dec25: packaging guards sweep-shaped names");

        // 3. 8.3 vs long form.
        check(iss.Contains("GetLongPathNameW@kernel32.dll") &&
              iss.Contains("LongFormPath(PrevDir)") &&
              iss.Contains("LongFormPath(AppDir)"),
            "ui1407dec25: installer compares long-form dirs");
        check(DocKeySanitizer.HasShortNameSegment(
                  @"C:\Users\ALI~1\Docs\Book.xlsx") &&
              DocKeySanitizer.HasShortNameSegment(
                  @"C:\Docs\BOOK~12.XLSX") &&
              !DocKeySanitizer.HasShortNameSegment(
                  @"C:\Users\Ali Hekmati\Docs\Book.xlsx") &&
              !DocKeySanitizer.HasShortNameSegment(
                  @"C:\Docs\a~b\Book.xlsx"),
            "ui1407dec25: 8.3 segment shape detected exactly");
        // Off Windows (this test host) or for a path that does
        // not exist, resolution is lexical and the forms stay
        // distinct; on Windows an existing document resolves
        // to one key. Never merge two different long paths.
        check(DocKeySanitizer.StableKey("excel",
                  @"C:\Users\Ali Hekmati\Docs\Book.xlsx", "Book.xlsx") !=
              DocKeySanitizer.StableKey("excel",
                  @"C:\Users\Ali Hekmati\Docs\Other.xlsx", "Other.xlsx"),
            "ui1407dec25: distinct long paths stay distinct");

        // 4. UpdateCheck malformed network JSON fails closed.
        check(UpdateCheck.ParseRelease(
                  "{\"tag_name\":{}}", "0.2").Status ==
                  UpdateCheckStatus.Failed &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.3\",\"html_url\":[]}",
                  "0.2").Status == UpdateCheckStatus.UpdateAvailable &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.3\",\"html_url\":[]}",
                  "0.2").ReleaseUrl == UpdateCheck.ReleasesUrl,
            "ui1407dec25: update non-string fields fail closed");
        check(UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.3\",\"draft\":\"true\"}",
                  "0.2").Status == UpdateCheckStatus.Failed &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.3\",\"prerelease\":1}",
                  "0.2").Status == UpdateCheckStatus.Failed &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.3\",\"draft\":false," +
                  "\"prerelease\":false}", "0.2").Status ==
                  UpdateCheckStatus.UpdateAvailable,
            "ui1407dec25: update draft/prerelease must be bool false");
        check(UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.3\",\"html_url\":" +
                  "\"https://github.com:8443/ali-shortcuts/omnix/releases\"}",
                  "0.2").ReleaseUrl == UpdateCheck.ReleasesUrl &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.3\",\"html_url\":" +
                  "\"https://github.com/ali-shortcuts/omnix/releasesXYZ\"}",
                  "0.2").ReleaseUrl == UpdateCheck.ReleasesUrl &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.3\",\"html_url\":" +
                  "\"https://github.com/ali-shortcuts/omnix/releases/tag/v0.3\"}",
                  "0.2").ReleaseUrl ==
                  "https://github.com/ali-shortcuts/omnix/releases/tag/v0.3",
            "ui1407dec25: update url pinned origin and path");
    }
}
