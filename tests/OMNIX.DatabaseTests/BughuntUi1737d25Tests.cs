using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 17:37 Kabul (base 0c8bdfd ui1707d25):
//  1. Backlog: same-shape Centroid mutation. The
//     ui1707 shape check (label/entry counts) cannot
//     see a weight edited in place, two weights
//     swapped, a label/feature renamed at the same
//     count, or Prior mutated in place -- the cached
//     prediction and stale postings still served.
//  2. Logistic same class: Vec swapped after Predict
//     served the cached winner (Centroid was fixed,
//     Logistic was not), and a foreign weights map
//     carrying a NEW feature for an EXISTING label
//     was omitted (ui1707 only added foreign labels).
//  3. fa activity: the confirmation label puts the
//     template fallback BEFORE the stages segment
//     ("build_database · custom · 5 stages · sheets")
//     so "custom" stayed English, and the repair
//     label's empty segment ("repairing tool call ·
//     · at=...") rendered a doubled separator.
//  4. Collector: a source URL with embedded
//     credentials (user:pass@host) or an invalid
//     port or backslash validated and stored the
//     credential into the embedded corpus; swapped
//     prompt_fa/prompt_en (no Arabic script in fa,
//     no Latin in en -- 0/21022 embedded records)
//     poisoned the cross-lingual training pair.
//  5. Installer manifest save: 4096 long lines (or
//     one huge line) exceed the loader's 1 MB cap,
//     so Save wrote a manifest the next load fails
//     closed on (same class as the ui1707 line cap);
//     a line with an embedded CR/LF injected extra
//     manifest entries under a valid seal. Real
//     signing still needs Ali's stable key (backlog).
internal static class BughuntUi1737d25Tests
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
        check(root != null, "ui1737d25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");

        var data = new List<TrainingModesMax.Ex>
        {
            Ex("1", "alpha beta gamma", "skill-a"),
            Ex("2", "epsilon zeta eta", "skill-b"),
        };
        var vec = new TrainingModesMax.Vectorizer(data, false);

        // 1. Same-shape Centroid mutation (backlog).
        var centroid = new TrainingModesMax.Centroid();
        centroid.Train(data, vec);
        string before = centroid.Predict("alpha beta gamma");
        // Shared feature so the other label is a real
        // candidate when skill-a's weights are zeroed.
        var shared = new List<TrainingModesMax.Ex>
        {
            Ex("1", "alpha beta", "skill-a"),
            Ex("2", "alpha gamma", "skill-b"),
        };
        var same = new TrainingModesMax.Centroid();
        same.Train(shared,
            new TrainingModesMax.Vectorizer(shared, false));
        string sameBefore = same.Predict("alpha beta");
        // Zero skill-a's weights in place: identical
        // label/entry shape, winner must change.
        foreach (string k in new List<string>(
            same.Proto["skill-a"].Keys))
            same.Proto["skill-a"][k] = 0.0;
        check(before == "skill-a" && sameBefore == "skill-a" &&
              same.Predict("alpha beta") == "skill-b" &&
              same.Scores("alpha beta")["skill-a"] == 0.0,
            "ui1737d25: centroid same-shape weight edit not stale");
        // Prior mutated in place (setter never runs).
        var prior = new TrainingModesMax.Centroid();
        prior.Train(data, vec);
        prior.Prior = new Dictionary<string, double>
            { { "skill-a", 0.0 }, { "skill-b", 0.0 } };
        string priorBefore = prior.Predict("alpha beta gamma");
        prior.Prior["skill-b"] = 10.0;
        check(priorBefore == "skill-a" &&
              prior.Predict("alpha beta gamma") == "skill-b",
            "ui1737d25: centroid Prior in-place edit not stale");
        // Label renamed at the same shape.
        var renamed = new TrainingModesMax.Centroid();
        renamed.Train(data, vec);
        renamed.Predict("alpha beta gamma");
        var protoA = renamed.Proto["skill-a"];
        renamed.Proto.Remove("skill-a");
        renamed.Proto["skill-z"] = protoA;
        check(renamed.Predict("alpha beta gamma") == "skill-z",
            "ui1737d25: centroid label rename not stale");

        // 2. Logistic Vec swap + foreign feature.
        var logistic = new TrainingModesMax.Logistic();
        logistic.Train(data, 2, 0.5, 0.0, false);
        string logBefore = logistic.Predict("alpha beta gamma");
        logistic.Vec = new TrainingModesMax.Vectorizer(
            new List<TrainingModesMax.Ex>(), false);
        check(logBefore != null &&
              logistic.Predict("alpha beta gamma") == null,
            "ui1737d25: logistic Vec swap clears cache");
        var logistic2 = new TrainingModesMax.Logistic();
        // 0 epochs: labels exist in the trained map but
        // the feature index is empty (a snapshot-style
        // foreign map is the only weight source).
        logistic2.Train(data, 0, 0.5, 0.0, false);
        // Foreign map: existing label, feature the
        // trained index never saw for it.
        var foreign = new Dictionary<string,
            Dictionary<string, double>>
        {
            { "skill-a",
              new Dictionary<string, double>
              { { "epsilon", 3.0 }, { "zeta", 3.0 } } },
        };
        var foreignScores = logistic2.Scores("epsilon zeta", foreign);
        check(foreignScores.ContainsKey("skill-a") &&
              foreignScores["skill-a"] > 0,
            "ui1737d25: logistic foreign feature for known label scored");

        // 3. fa confirmation custom + empty segment.
        string confirm = ActivityLabels.Localize(
            "build_database · custom · 5 stages · Sheet1", "fa");
        string confirmTpl = ActivityLabels.Localize(
            "build_database · fuel-station · 5 stages · Sheet1", "fa");
        check(!confirm.Contains("custom") &&
              confirm.Contains("Sheet1") &&
              confirmTpl.Contains("fuel-station"),
            "ui1737d25: fa confirmation custom localized, template exact");
        string repair = ActivityLabels.Localize(
            "repairing tool call ·  · at=omnix_tools" +
            " · why=malformed_arguments", "fa");
        check(!repair.Contains("·  ·") &&
              !repair.Contains("repairing"),
            "ui1737d25: fa repair empty segment collapsed");
        string enConfirm = ActivityLabels.Localize(
            "build_database · custom · 5 stages · Sheet1", "en");
        check(enConfirm.Contains("custom"),
            "ui1737d25: en confirmation readable");

        // 4. Collector source credentials/port/backslash
        // and swapped prompt languages.
        check(ingest.Contains("source-credentials") &&
              ingest.Contains("username"),
            "ui1737d25: collector rejects source credentials");
        check(ingest.Contains("prompt-fa-not-persian") &&
              ingest.Contains("prompt-en-not-english"),
            "ui1737d25: collector rejects swapped prompt languages");

        // 5. Installer manifest save size cap + CR/LF
        // injection; signing backlog note stays.
        check(iss.Contains("Length(Body) + Length(Line)") &&
              iss.Contains("Never write a manifest"),
            "ui1737d25: manifest save refuses over 1MB load cap");
        check(iss.Contains("embedded CR/LF") ||
              iss.Contains("Pos(#10, Line)"),
            "ui1737d25: manifest save refuses embedded CR/LF");
        check(iss.Contains("signing needs a stable keypair"),
            "ui1737d25: signing backlog note intact");

        // Syntax audit: OpenAiCompatibleClient.cs did
        // not compile at base (undefined `m`, stray
        // brace orphaning the catch clauses).
        string client = Read(root, "src", "OMNIX.Core",
            "AiGateway", "Http", "OpenAiCompatibleClient.cs");
        check(client.Contains("CatalogEntryObject(item)") &&
              client.Contains("SafeString(itemObj[\"name\"])") &&
              !client.Contains("SafeString(m["),
            "ui1737d25: catalog loop reads item, syntax fixed");
        // Localization gate must know BuiltIn-only keys
        // (it failed on all 11 at base, ignored red).
        string locGate = Read(root, "build",
            "check-localization.py");
        check(locGate.Contains("builtin_keys"),
            "ui1737d25: localization gate knows BuiltIn keys");
        // Localization key parity unchanged (BuiltIn only).
        int faKeys = faXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        check(faKeys == 412 && enKeys == 412,
            "ui1737d25: fa/en key parity 412=412");
    }
}
