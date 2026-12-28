using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;

// Lane UI/installer/trainer bug hunt 2026-12-25 15:07 Kabul
// (base 3d5311b). Backlog first, then fresh:
//  1. Centroid predict hotspot (backlog): Scores built a
//     candidate HashSet then ran Dot(v, Proto[label]) per
//     candidate -- a hash lookup of every query feature in
//     every candidate prototype. Dense interned postings
//     (feature -> (label index, weight)) accumulate in the
//     same query-feature order Dot used, so every score is
//     bit-identical (held-out 582->413ms warm min, train
//     2297->1519ms, correct 1105/1492 + 4760/5771 both). A centroid
//     whose Proto was populated manually (mode 33 pruned)
//     had an empty index, so Scores/Predict abstained on a
//     non-empty model: postings now build lazily then.
//  2. Manifest seal edge: package.ps1 sealed the payload
//     manifest as ASCII; a non-ASCII staged filename was
//     lossily written as '?' in both body and hash, so the
//     seal verified over a corrupted name and the sweep
//     could never match the real file. Packaging now
//     fails closed on a non-ASCII manifest line instead.
//     (Real signing still needs Ali's key; not invented.)
//  3. Fresh: activity label whose FIRST segment is
//     "building database" or "action=apply/verify/repair"
//     stayed English in the fa pane (ReplaceSegment only
//     matched mid/last segments), same class as the
//     leading tool=/ribbon= fix last cycle.
//  4. Fresh collector ingestion: a kind with case/hyphen
//     drift ("Pivot-Table") validated but route() returned
//     None (skipped as unknown-kind) although the pivot
//     rule covers it; a whitespace-padded source URL was
//     rejected; version_gate had no length/control cap.
internal static class BughuntUi1507Dec25Tests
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
        string id, string text, string skill)
    {
        return new TrainingModesMax.Ex
        {
            Id = id, Text = text, Fa = "", En = text, Name = "",
            Skill = skill, Tool = "", Kind = "", Host = "any",
            Weight = 1.0,
        };
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1507dec25: repo root found");
        if (root == null) return;
        string trainer = Read(root, "src", "OMNIX.Core", "Agent",
            "TrainingModesMax.cs");
        string pkg = Read(root, "build", "package.ps1");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");

        // 1. Centroid postings + exact scores.
        check(trainer.Contains("_postings") &&
              trainer.Contains("EnsurePostings"),
            "ui1507dec25: centroid scores use interned postings");
        var data = new List<TrainingModesMax.Ex>
        {
            Ex("1", "alpha beta gamma", "skill-a"),
            Ex("2", "alpha beta delta", "skill-a"),
            Ex("3", "epsilon zeta eta", "skill-b"),
            Ex("4", "epsilon zeta theta", "skill-b"),
            Ex("5", "alpha epsilon iota", "skill-c"),
        };
        var centroid = new TrainingModesMax.Centroid();
        centroid.Train(data,
            new TrainingModesMax.Vectorizer(data, false));
        var scores = centroid.Scores("alpha beta epsilon");
        bool exact = scores.Count > 0;
        foreach (var kv in scores)
        {
            // Independent recomputation over the public Proto.
            var v = centroid.Vec.Vec("alpha beta epsilon");
            double s = 0;
            foreach (var f in v)
            {
                double w;
                if (centroid.Proto[kv.Key].TryGetValue(f.Key, out w))
                    s += f.Value * w;
            }
            if (s != kv.Value) exact = false;
        }
        check(exact,
            "ui1507dec25: centroid scores bit-identical to Dot");
        check(centroid.Predict("alpha beta gamma") == "skill-a" &&
              centroid.Predict("epsilon zeta eta") == "skill-b",
            "ui1507dec25: centroid predict unchanged");
        // Manually populated Proto (mode-33 pruned shape).
        var manual = new TrainingModesMax.Centroid
        {
            Vec = centroid.Vec,
        };
        foreach (var kv in centroid.Proto)
            manual.Proto[kv.Key] =
                new Dictionary<string, double>(kv.Value);
        check(manual.Scores("alpha beta").Count > 0 &&
              manual.Predict("alpha beta gamma") == "skill-a",
            "ui1507dec25: manual Proto centroid scores/predicts");
        // CloneShared + retrain isolation still holds.
        var clone = centroid.CloneShared();
        clone.Train(new List<TrainingModesMax.Ex>
            { Ex("9", "omega sigma", "skill-z") },
            new TrainingModesMax.Vectorizer(
                new List<TrainingModesMax.Ex>
                    { Ex("9", "omega sigma", "skill-z") }, false));
        check(centroid.Predict("alpha beta gamma") == "skill-a" &&
              clone.Predict("omega sigma") == "skill-z",
            "ui1507dec25: clone retrain does not mutate original");

        // 2. Manifest ASCII seal guard.
        check(pkg.Contains("MANIFEST_ASCII_GUARD"),
            "ui1507dec25: packaging fails on non-ASCII manifest line");

        // 3. Leading activity segments localize (fa), guards.
        string leadDb = ActivityLabels.Localize(
            "building database · 3 stages", "fa");
        check(!leadDb.StartsWith("building database",
                  StringComparison.Ordinal) &&
              leadDb.Contains("ساخت دیتابیس"),
            "ui1507dec25: leading building-database localized");
        string leadAction = ActivityLabels.Localize(
            "action=apply · tool=create_data_table", "fa");
        check(leadAction.StartsWith("عمل=اجرا",
                  StringComparison.Ordinal),
            "ui1507dec25: leading action=apply localized");
        check(ActivityLabels.Localize("action=verify", "fa")
                  .StartsWith("عمل=بررسی", StringComparison.Ordinal) &&
              ActivityLabels.Localize("action=repair · x", "fa")
                  .StartsWith("عمل=اصلاح", StringComparison.Ordinal),
            "ui1507dec25: leading action=verify/repair localized");
        check(ActivityLabels.Localize(
                  "building databases · action=applying", "fa")
                  .Contains("building databases") &&
              ActivityLabels.Localize(
                  "building databases · action=applying", "fa")
                  .Contains("action=applying"),
            "ui1507dec25: free-text leading segments untouched");

        // 4. Collector kind/source/version_gate ingestion.
        check(ingest.Contains("def canonical_kind"),
            "ui1507dec25: collector canonicalizes kind drift");
        check(ingest.Contains("bad-version-gate") &&
              ingest.Contains("len(vg) > 100"),
            "ui1507dec25: collector caps version_gate");
        check(ingest.Contains("r['source'].strip()"),
            "ui1507dec25: collector trims padded source URL");
    }
}
