using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 16:07 Kabul (base 4527935 ui1507dec25):
//  1. Stale ui1207 orphan-sweep contract: it still demanded
//     the raw SaveStringToFile append into the installed
//     manifest that ui1437dec25 replaced with the resealed
//     pending manifest (raw append breaks the integrity
//     seal). Contract updated in BughuntUi1207Tests to the
//     AppendPendingPayloadName retry; asserted here too.
//  2. Centroid.Train(data, null) crashed: Vec was defaulted
//     to an empty vectorizer but the loop still called
//     vec.Vec on the null parameter.
//  3. Vec/Train allocation (backlog): every Vec call built
//     v.Keys.ToList() + LINQ Sum just to normalize, Train
//     did the same per prototype, and the unigram-only
//     vectorizer re-tokenized the same text on every call
//     (word/char features were cached, unigram was not).
//     Keys are now tracked on first insert, norms are
//     manual loops, unigram tokens are cached like the
//     other feature kinds. Values bit-identical.
//  4. Fresh fa activity leaks: a label starting with the
//     canonical "build_database ·" stayed English (only
//     "building database" localized); no-valid-answer
//     why=no_model_selected / why=discovery_loop had no
//     Purpose wording; evidence inner keys (provider=,
//     error=) and trailing model=/images=/
//     retry_after_seconds=/discovery= segments stayed
//     English in the fa pane.
internal static class BughuntUi1607Dec25Tests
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
        check(root != null, "ui1607dec25: repo root found");
        if (root == null) return;
        string iss = File.ReadAllText(Path.Combine(root,
            "installer", "installer.iss"));
        string trainer = File.ReadAllText(Path.Combine(root,
            "src", "OMNIX.Core", "Agent", "TrainingModesMax.cs"));

        // 1. Orphan retry goes through the resealed pending
        // manifest, never a raw append to the sealed one.
        check(iss.Contains("AppendPendingPayloadName(OrphanName)") &&
              !iss.Contains("OrphanName + #13#10, True)"),
            "ui1607dec25: orphan retry via resealed pending manifest");

        // 2. Null vectorizer: abstain, never throw.
        var data = new List<TrainingModesMax.Ex>
        {
            Ex("1", "alpha beta gamma", "skill-a"),
            Ex("2", "epsilon zeta eta", "skill-b"),
        };
        var centroid = new TrainingModesMax.Centroid();
        bool threw = false;
        try { centroid.Train(data, null); }
        catch { threw = true; }
        check(!threw && centroid.Predict("alpha beta") == null,
            "ui1607dec25: centroid train null vectorizer abstains");

        // 3. Allocation: no Keys.ToList normalization left in
        // Vec/Train, unigram tokens cached; values exact.
        check(!trainer.Contains("v.Keys.ToList()") &&
              !trainer.Contains("kv.Value.Keys.ToList()") &&
              trainer.Contains("UniCache"),
            "ui1607dec25: vec/train normalize without Keys.ToList");
        var vec = new TrainingModesMax.Vectorizer(data, false, true);
        var v1 = vec.Vec("alpha beta alpha");
        var v2 = vec.Vec("alpha beta alpha");
        double norm = 0;
        foreach (var kv in v1) norm += kv.Value * kv.Value;
        check(v1.Count == 2 && Math.Abs(norm - 1.0) < 1e-12 &&
              v1["alpha"] == v2["alpha"] && v1["beta"] == v2["beta"] &&
              v1["alpha"] > v1["beta"],
            "ui1607dec25: vec values exact after allocation fix");
        var trained = new TrainingModesMax.Centroid();
        trained.Train(data,
            new TrainingModesMax.Vectorizer(data, false));
        check(trained.Predict("alpha beta gamma") == "skill-a" &&
              trained.Predict("epsilon zeta") == "skill-b",
            "ui1607dec25: centroid predictions exact after fix");

        // 4. fa activity leaks.
        string build = ActivityLabels.Localize(
            "build_database · shop · at=database · why=build_locally",
            "fa");
        check(!build.Contains("build_database") &&
              build.Contains("shop"),
            "ui1607dec25: fa leading build_database localized");
        string noModel = ActivityLabels.Localize(
            "no valid answer · Groq · why=no_model_selected" +
            " · evidence=provider=groq · model=none", "fa");
        check(!noModel.Contains("no model selected") &&
              !noModel.Contains("provider=") &&
              !noModel.Contains("model=") &&
              noModel.Contains("groq"),
            "ui1607dec25: fa no-model evidence localized");
        string circuit = ActivityLabels.Localize(
            "no valid answer · Groq · why=provider_circuit_open" +
            " · evidence=error=PROVIDER_ERROR" +
            " · retry_after_seconds=30", "fa");
        check(!circuit.Contains("error=") &&
              !circuit.Contains("retry_after_seconds") &&
              circuit.Contains("PROVIDER_ERROR") &&
              circuit.Contains("30"),
            "ui1607dec25: fa circuit evidence localized");
        string loop = ActivityLabels.Localize(
            "no valid answer · Groq · why=discovery_loop" +
            " · evidence=tool=list_office_capabilities" +
            " · discovery=3 · successfulWrites=0", "fa");
        check(!loop.Contains("discovery loop") &&
              !loop.Contains("discovery=") &&
              loop.Contains("list_office_capabilities"),
            "ui1607dec25: fa discovery-loop evidence localized");
        string vision = ActivityLabels.Localize(
            "no valid answer · Groq · why=vision_not_supported" +
            " · evidence=error=MODEL_ERROR · images=True", "fa");
        check(!vision.Contains("images=") &&
              vision.Contains("MODEL_ERROR"),
            "ui1607dec25: fa vision evidence localized");
        // English pane keeps readable canonical wording.
        string en = ActivityLabels.Localize(
            "build_database · shop · at=database · why=build_locally",
            "en");
        check(en.StartsWith("building database", StringComparison.Ordinal),
            "ui1607dec25: en leading build_database readable");
    }
}
