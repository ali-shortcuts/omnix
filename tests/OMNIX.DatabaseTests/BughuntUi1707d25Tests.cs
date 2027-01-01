using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 17:07 Kabul (base 92a7284 ui1637dec25):
//  1. Fresh fa activity leaks: the FIRST evidence
//     segment (evidence=finish=length /
//     evidence=model=none / evidence=images=True /
//     evidence=detail=...) localized only its inner
//     KEY; the canonical VALUE stayed English (the
//     ui1637 check only asserted the key was gone).
//     finish=error / finish=eof_unverified had no fa
//     wording at all, and the plan label's trailing
//     "custom" template fallback stayed English.
//     Exact tool/provider/error-code values must pass
//     through untouched.
//  2. Trainer stale/foreign state: a manually
//     populated Centroid mutated after the first
//     Predict (label added/removed, Proto replaced,
//     Vec swapped) served the cached prediction and
//     stale postings forever; Logistic Scores over a
//     foreign weights map silently omitted labels
//     absent from the trained index.
//  3. Collector: control/bidi-override characters in
//     required fields, punctuation-only answer/
//     guidance (normalized empty, like the prompts
//     fixed last cycle), and source URLs with inner
//     whitespace or no host all validated and were
//     stored into the embedded corpus.
//  4. Installer manifest save: merged previous+
//     pending lists can exceed the 4096 load cap;
//     SavePayloadManifest then wrote a manifest the
//     next load fails closed on, losing the pending
//     retry record. Save must dedupe and refuse to
//     write an unloadable manifest. Real signing
//     still needs Ali's stable key (backlog).
internal static class BughuntUi1707d25Tests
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
        check(root != null, "ui1707d25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");

        // 1. fa evidence-inner values + plan custom.
        string finishFirst = ActivityLabels.Localize(
            "no valid answer · Groq · why=output_truncated" +
            " · evidence=finish=length" +
            " · tool=build_database", "fa");
        check(!finishFirst.Contains("length") &&
              finishFirst.Contains("build_database"),
            "ui1707d25: fa evidence finish value localized");
        string finishFilter = ActivityLabels.Localize(
            "no valid answer · Groq · why=provider_refusal" +
            " · evidence=finish=content_filter · chars=12", "fa");
        string finishError = ActivityLabels.Localize(
            "no valid answer · Groq · why=provider_error" +
            " · evidence=finish=error · chars=0", "fa");
        string finishEof = ActivityLabels.Localize(
            "no valid answer · Groq · why=empty_response" +
            " · evidence=finish=eof_unverified" +
            " · repairTurns=1", "fa");
        check(!finishFilter.Contains("content_filter") &&
              !finishFilter.Contains("content filter") &&
              !finishError.Contains("=error") &&
              !finishEof.Contains("eof"),
            "ui1707d25: fa finish filter/error/eof localized");
        string modelNone = ActivityLabels.Localize(
            "no valid answer · Groq · why=no_model_selected" +
            " · evidence=provider=groq · model=none", "fa");
        string modelFirst = ActivityLabels.Localize(
            "no valid answer · Groq · why=no_model_selected" +
            " · evidence=model=none · provider=groq", "fa");
        check(!modelNone.Contains("none") &&
              !modelFirst.Contains("none") &&
              modelFirst.Contains("groq"),
            "ui1707d25: fa evidence model=none localized");
        string imagesFirst = ActivityLabels.Localize(
            "no valid answer · Groq" +
            " · why=vision_not_supported" +
            " · evidence=images=True" +
            " · error=MODEL_ERROR", "fa");
        string detailFirst = ActivityLabels.Localize(
            "no valid answer · Groq" +
            " · why=malformed_tool_args" +
            " · evidence=detail=arguments_too_large" +
            " · tool=build_database", "fa");
        check(!imagesFirst.Contains("True") &&
              imagesFirst.Contains("MODEL_ERROR") &&
              !detailFirst.Contains("arguments") &&
              detailFirst.Contains("build_database"),
            "ui1707d25: fa evidence images/detail first localized");
        string planCustom = ActivityLabels.Localize(
            "plan · 5 stages · custom", "fa");
        string planTemplate = ActivityLabels.Localize(
            "plan · 5 stages · fuel-station", "fa");
        check(!planCustom.Contains("custom") &&
              planTemplate.Contains("fuel-station"),
            "ui1707d25: fa plan custom localized, template exact");
        // Guards: en stays readable; a sheet named
        // "custom" outside the plan label is exact.
        string en = ActivityLabels.Localize(
            "plan · 5 stages · custom", "en");
        string sheet = ActivityLabels.Localize(
            "search_document · custom · at=document" +
            " · why=find_in_document", "fa");
        check(en.Contains("custom") && sheet.Contains("custom"),
            "ui1707d25: en readable, sheet custom untouched");

        // 2. Trainer stale/foreign state.
        var data = new List<TrainingModesMax.Ex>
        {
            Ex("1", "alpha beta gamma", "skill-a"),
            Ex("2", "epsilon zeta eta", "skill-b"),
        };
        var vec = new TrainingModesMax.Vectorizer(data, false);
        var centroid = new TrainingModesMax.Centroid();
        centroid.Train(data, vec);
        string before = centroid.Predict("alpha beta gamma");
        // Manually add a stronger label after Predict:
        // cached prediction + stale postings hid it.
        var strong = new Dictionary<string, double>();
        foreach (var kv in centroid.Proto["skill-a"])
            strong[kv.Key] = kv.Value * 4;
        centroid.Proto["skill-c"] = strong;
        check(before == "skill-a" &&
              centroid.Predict("alpha beta gamma") == "skill-c" &&
              centroid.Scores("alpha beta gamma")
                  .ContainsKey("skill-c"),
            "ui1707d25: centroid added label not stale-cached");
        centroid.Proto.Remove("skill-c");
        centroid.Proto.Remove("skill-a");
        check(centroid.Predict("alpha beta gamma") != "skill-a",
            "ui1707d25: centroid removed label not stale-cached");
        var swapped = new TrainingModesMax.Centroid();
        swapped.Train(data, vec);
        swapped.Predict("alpha beta gamma");
        swapped.Vec = new TrainingModesMax.Vectorizer(
            new List<TrainingModesMax.Ex>(), false);
        check(swapped.Predict("alpha beta gamma") == null,
            "ui1707d25: centroid Vec swap clears cache");
        var logistic = new TrainingModesMax.Logistic();
        logistic.Train(data, 2, 0.5, 0.0, false);
        var foreign = new Dictionary<string,
            Dictionary<string, double>>
        {
            { "skill-foreign",
              new Dictionary<string, double>
              { { "alpha", 3.0 }, { "beta", 3.0 } } },
        };
        var foreignScores = logistic.Scores("alpha beta", foreign);
        check(foreignScores.ContainsKey("skill-foreign") &&
              foreignScores["skill-foreign"] > 0,
            "ui1707d25: logistic foreign weights label scored");

        // 3. Collector ingestion contract.
        check(ingest.Contains("bad-chars-") &&
              ingest.Contains("\\u202a"),
            "ui1707d25: collector rejects control/bidi chars");
        check(ingest.Contains("empty-answer") &&
              ingest.Contains("empty-guidance"),
            "ui1707d25: collector rejects empty answer/guidance");
        check(ingest.Contains("source-not-url") &&
              ingest.Contains("urlparse"),
            "ui1707d25: collector source needs host, no spaces");

        // 4. Installer manifest save cap + dedupe; real
        // signing backlog note stays (Ali's key, not ours).
        check(iss.Contains("Never write a manifest") &&
              iss.Contains("Seen.IndexOf(Line)"),
            "ui1707d25: manifest save dedupes, refuses over cap");
        check(iss.Contains("Real") &&
              iss.Contains("signing needs a stable keypair"),
            "ui1707d25: signing backlog note intact");

        // Localization key parity unchanged (BuiltIn only).
        int faKeys = faXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        check(faKeys == 412 && enKeys == 412,
            "ui1707d25: fa/en key parity 412=412");
    }
}
