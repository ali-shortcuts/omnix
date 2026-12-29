using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;

// Lane UI/installer/trainer bug hunt 2026-12-25 14:37 Kabul
// (base e22295d). Backlog first, then fresh:
//  1. Manifest signing gap: the payload manifest was plain
//     unsigned text; identity lines are copyable, so a
//     planted/corrupt manifest could drive the orphan and
//     targeted sweeps (name-shape gates only bounded the
//     blast radius). Real authenticity needs a stable
//     signing keypair (private key in Ali/CI custody,
//     public key pinned in installer.iss) which does not
//     exist yet and must not be committed. What is
//     implementable now: a SHA-256 integrity line written
//     by packaging (and by the installer for the pending
//     manifest) and verified fail-closed on every load --
//     a missing/mismatched integrity line yields an empty
//     manifest, so no sweep runs on it. That proves the
//     manifest is byte-identical to what packaging/the
//     installer wrote (corruption/truncation/tamper-evident
//     unless the attacker recomputes the hash); it is NOT
//     authenticity against an attacker who can write the
//     install folder and recompute SHA-256. That residual
//     gap stays in backlog pending Ali's stable key.
//  2. TrainAll next hotspot: profiled this cycle on the
//     7,263 corpus (train 5,771 / held-out 1,492): Knn
//     predict held-out 65.2s wall (1,080/1,492 correct),
//     Knn predict train-excluding-self 73.7s, vs centroid
//     fit 1.4s, centroid predict held-out 2.8s
//     (1,105/1,492), centroid predict train 9.3s. Knn is
//     the dominant lane: dictionary score accumulation
//     with a _vecs[i][feature] lookup per posting plus a
//     LINQ full sort. Dense interned postings + flat score
//     array + touched list, same feature order, same
//     per-doc addition order, same ranking total order
//     (score desc, Id ordinal, first-touch for exact
//     duplicates): identical neighbours and accuracy.
//  3. 8.3 short path without existing ancestor: installer
//     LongFormPath called GetLongPathNameW on the whole
//     path only, so a not-yet-created install folder under
//     an 8.3 ancestor (C:\Users\ALI~1\...\OMNIX) failed to
//     resolve and PreviousInstallDirConflict refused its
//     own long-form upgrade as a different folder. Resolve
//     the longest existing ancestor and re-attach the
//     remainder (DocKeySanitizer already did); a path with
//     no existing ancestor beyond the root stays lexical,
//     never guessed. Forward slashes normalize first.
//  4. Fresh: corpus collector validation checked required
//     fields only; a record whose optional name/guidance
//     was a JSON object/array passed ingestion, then the
//     (string) casts in SearchText/Search/FromCorpus threw
//     and corpus search died for every query. Optional
//     fields are type/length validated at ingestion.
//  5. Fresh: activity label starting with the canonical
//     "tool="/ "ribbon=" segment stayed English in the fa
//     pane (only the " · tool=" mid-label form localized).
internal static class BughuntUi1437Dec25Tests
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
        check(root != null, "ui1437dec25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string pkg = Read(root, "build", "package.ps1");
        string trainer = Read(root, "src", "OMNIX.Core", "Agent",
            "TrainingModesMax.cs");
        string corpus = Read(root, "src", "OMNIX.Core", "Agent",
            "KnowledgeCorpus.cs");

        // 1. Manifest integrity, fail closed.
        check(iss.Contains("function ManifestIntegrityOk") &&
              iss.Contains("#sha256=") &&
              iss.Contains("GetSHA256OfString"),
            "ui1437dec25: installer verifies manifest sha256 line");
        check(iss.Contains("if not ManifestIntegrityOk(Raw) then"),
            "ui1437dec25: unverified manifest loads empty (no sweep)");
        check(pkg.Contains("#sha256=") &&
              pkg.Contains("MANIFEST_INTEGRITY"),
            "ui1437dec25: packaging writes manifest integrity line");
        check(iss.Contains("function SavePayloadManifest") &&
              iss.Contains("SavePayloadManifest(ExpandConstant('{app}')"),
            "ui1437dec25: pending manifest saved with integrity");
        check(iss.Contains("never append to the integrity-sealed manifest"),
            "ui1437dec25: locked orphan retries via pending, not append");

        // 2. Knn dense postings, exact neighbours.
        check(trainer.Contains("_postingDocs") &&
              trainer.Contains("_postingVals") &&
              trainer.Contains("Dense postings"),
            "ui1437dec25: knn dense interned postings");
        var knnType = typeof(TrainingModesMax).GetNestedType(
            "Knn", BindingFlags.NonPublic);
        check(knnType != null, "ui1437dec25: knn type present");
        if (knnType != null)
        {
            var knn = Activator.CreateInstance(knnType, true);
            var train = new List<TrainingModesMax.Ex>
            {
                Ex("b2", "alpha beta", "b"),
                Ex("a1", "alpha beta", "a"),
                Ex("c3", "gamma delta", "c"),
                Ex("a2", "alpha gamma", "a"),
            };
            knnType.GetMethod("Train").Invoke(
                knn, new object[] { train });
            var neighbors = (List<KeyValuePair<int, double>>)
                knnType.GetMethod("Neighbors").Invoke(
                    knn, new object[] { "alpha beta", 4, null });
            // Identical vectors tie on score; Id ordinal breaks
            // the tie (a1 before b2) exactly as before.
            check(neighbors.Count >= 2 &&
                  train[neighbors[0].Key].Id == "a1" &&
                  train[neighbors[1].Key].Id == "b2" &&
                  neighbors[0].Value == neighbors[1].Value,
                "ui1437dec25: knn tie order by id ordinal exact");
            string pred = (string)knnType.GetMethod("Predict")
                .Invoke(knn, new object[] { "gamma delta", 1, null });
            check(pred == "c",
                "ui1437dec25: knn predict nearest exact");
            var excl = (List<KeyValuePair<int, double>>)
                knnType.GetMethod("Neighbors").Invoke(
                    knn, new object[] { "alpha beta", 4, "a1" });
            check(excl.All(n => train[n.Key].Id != "a1") &&
                  excl.Count > 0 && train[excl[0].Key].Id == "b2",
                "ui1437dec25: knn excludeId exact");
        }

        // 3. 8.3 ancestor resolution in the installer.
        check(iss.Contains("LongestExistingAncestor") ||
              (iss.Contains("Candidate") && iss.Contains("Remainder") &&
               iss.Contains("GetLongPathNameW(Candidate")),
            "ui1437dec25: long-form resolves existing ancestor");
        check(iss.Contains("StringChange(Result, '/', '\\')") ||
              iss.Contains("StringChange(Path, '/', '\\')") ||
              iss.Contains("StringChange(Candidate, '/', '\\')"),
            "ui1437dec25: long-form normalizes forward slashes");

        // 4. Corpus optional-field validation.
        check(corpus.Contains("OptionalFields"),
            "ui1437dec25: corpus validates optional fields");
        var isValid = typeof(KnowledgeCorpus).GetMethod(
            "IsValidRecord",
            BindingFlags.NonPublic | BindingFlags.Static);
        check(isValid != null, "ui1437dec25: corpus validator present");
        if (isValid != null)
        {
            Func<JObject, bool> valid = r => (bool)isValid.Invoke(
                null, new object[]
                {
                    r, new HashSet<string>(StringComparer.Ordinal),
                });
            var good = JObject.Parse(
                "{\"id\":\"x1\",\"kind\":\"k\",\"host\":\"Excel\"," +
                "\"prompt_en\":\"a\",\"prompt_fa\":\"b\"," +
                "\"answer\":\"c\",\"expected_skill\":\"s\"," +
                "\"expected_tool\":\"t\",\"source\":\"src\"," +
                "\"name\":\"n\",\"guidance\":\"g\"}");
            check(valid(good),
                "ui1437dec25: corpus valid record accepted");
            var badGuidance = JObject.Parse(
                "{\"id\":\"x2\",\"kind\":\"k\",\"host\":\"Excel\"," +
                "\"prompt_en\":\"a\",\"prompt_fa\":\"b\"," +
                "\"answer\":\"c\",\"expected_skill\":\"s\"," +
                "\"expected_tool\":\"t\",\"source\":\"src\"," +
                "\"guidance\":{\"nested\":true}}");
            check(!valid(badGuidance),
                "ui1437dec25: corpus object guidance rejected");
            var badName = JObject.Parse(
                "{\"id\":\"x3\",\"kind\":\"k\",\"host\":\"Excel\"," +
                "\"prompt_en\":\"a\",\"prompt_fa\":\"b\"," +
                "\"answer\":\"c\",\"expected_skill\":\"s\"," +
                "\"expected_tool\":\"t\",\"source\":\"src\"," +
                "\"name\":[\"n\"]}");
            check(!valid(badName),
                "ui1437dec25: corpus array name rejected");
        }

        // 5. Activity label leading tool=/ribbon= segment.
        string actFa = ActivityLabels.Localize(
            "tool=build_database · complete", "fa");
        check(!actFa.StartsWith("tool=", StringComparison.Ordinal) &&
              actFa.Contains("build_database"),
            "ui1437dec25: fa activity leading tool= localized");
        string actEn = ActivityLabels.Localize(
            "tool=build_database · complete", "en");
        check(actEn.StartsWith("Tool=build_database",
                  StringComparison.Ordinal),
            "ui1437dec25: en activity leading tool= localized");

        // fa/en key parity (410 each).
        string fa = Read(root, "src", "OMNIX.Core", "Localization",
            "Strings-fa.xml");
        string en = Read(root, "src", "OMNIX.Core", "Localization",
            "Strings-en.xml");
        Func<string, List<string>> keys = text =>
            System.Text.RegularExpressions.Regex.Matches(
                    text, "x:Key=\"([^\"]+)\"")
                .Cast<System.Text.RegularExpressions.Match>()
                .Select(m => m.Groups[1].Value)
                .OrderBy(k => k, StringComparer.Ordinal).ToList();
        var faKeys = keys(fa);
        var enKeys = keys(en);
        check(faKeys.Count == enKeys.Count &&
              faKeys.SequenceEqual(enKeys) && faKeys.Count == 410,
            "ui1437dec25: fa/en key parity " + faKeys.Count +
            "/" + enKeys.Count);
    }
}
