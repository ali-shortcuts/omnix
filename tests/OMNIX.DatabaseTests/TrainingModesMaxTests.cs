using System;
using System.Linq;
using OMNIX.Core.Agent;

// Training modes 10-40 (TrainingModesMax) measured on the held-out
// split of the full 19,557-record corpus, plus the expanded trainer
// exercise modes. Thresholds sit below measured values so regressions
// fail without claiming perfection; weak modes stay honestly visible.
internal static class TrainingModesMaxTests
{
    public static void Run(Action<bool, string> check,
        Action<object, object, string> eq)
    {
        var report = TrainingModesMax.TrainAll();
        Console.WriteLine("training-modes-max: " + report.Summary());
        eq(19557, report.Examples, "training-max: all corpus examples");
        eq(165, report.Labels, "training-max: 165 skill labels");
        check(report.TestCount > 600,
            "training-max: held-out split " + report.TestCount);
        check(report.Metrics.Count >= 40,
            "training-max: measured metrics " + report.Metrics.Count);

        Func<string, double> m = k => report.Metrics[k];
        // Core classifiers beat the majority-class floor by a wide margin.
        check(m("10-centroid") > 0.70, "training-max: centroid " + m("10-centroid").ToString("0.000"));
        check(m("11-knn5") > 0.55, "training-max: knn " + m("11-knn5").ToString("0.000"));
        check(m("12-logistic") > 0.70, "training-max: logistic " + m("12-logistic").ToString("0.000"));
        check(m("13-ensemble") >= m("10-centroid") - 0.02,
            "training-max: ensemble " + m("13-ensemble").ToString("0.000"));
        check(m("14-bagging") > 0.65, "training-max: bagging " + m("14-bagging").ToString("0.000"));
        check(m("15-cv-mean") > 0.70 && m("15-cv-std") < 0.10,
            "training-max: cv " + m("15-cv-mean").ToString("0.000") +
            "+/-" + m("15-cv-std").ToString("0.000"));
        check(m("16-balanced-macro") >= m("16-plain-macro") - 0.02,
            "training-max: balanced macro " + m("16-balanced-macro").ToString("0.000") +
            " vs plain " + m("16-plain-macro").ToString("0.000"));
        check(m("17-focal") > 0.65, "training-max: focal " + m("17-focal").ToString("0.000"));
        check(m("18-active") >= m("18-random") - 0.03,
            "training-max: active " + m("18-active").ToString("0.000") +
            " vs random " + m("18-random").ToString("0.000"));
        // Honest negative: pseudo-labelling template-heavy pool data
        // on the leakage-safe group split; wider/lighter gate
        // (conf>0.30, margin>0.10, cap60, weight0.15) measured
        // 0.6997 vs seed 0.692 at 8,503 records.
        check(m("19-self-trained") > 0.70 && m("19-self-trained") >= m("19-seed30") - 0.01,
            "training-max: self-trained " + m("19-self-trained").ToString("0.000") +
            " vs seed " + m("19-seed30").ToString("0.000"));
        // Leakage-safe group split (bh1807) removed duplicate-prompt
        // leakage that inflated cross-lingual/few-shot scores; floors
        // below are the honest measured levels on the 7,652 corpus.
        check(m("20-fa-to-en") > 0.55 && m("20-en-to-fa") > 0.55,
            "training-max: fa/en cross " + m("20-fa-to-en").ToString("0.000") +
            "/" + m("20-en-to-fa").ToString("0.000"));
        check(m("21-robust-noise") >= m("21-noise-acc") - 0.02,
            "training-max: robust noise " + m("21-robust-noise").ToString("0.000") +
            " vs plain " + m("21-noise-acc").ToString("0.000"));
        check(m("22-char-ngram") > 0.50,
            "training-max: char ngram " + m("22-char-ngram").ToString("0.000"));
        check(m("23-denoised-masked") >= m("23-masked-acc") - 0.02,
            "training-max: denoised " + m("23-denoised-masked").ToString("0.000"));
        check(m("24-mixup") > 0.65, "training-max: mixup " + m("24-mixup").ToString("0.000"));
        check(m("25-distilled") >= m("19-seed30") - 0.02,
            "training-max: distilled " + m("25-distilled").ToString("0.000"));
        check(m("26-continual-final") > 0.65,
            "training-max: continual " + m("26-continual-final").ToString("0.000"));
        check(m("27-fewshot3") > 0.38,
            "training-max: few-shot " + m("27-fewshot3").ToString("0.000"));
        check(m("28-hierarchical") > 0.60 && m("28-host-acc") > 0.70,
            "training-max: hierarchical " + m("28-hierarchical").ToString("0.000"));
        check(m("29-tool-acc") > 0.50 && m("29-kind-acc") > 0.50,
            "training-max: multi-task tool/kind " +
            m("29-tool-acc").ToString("0.000") + "/" +
            m("29-kind-acc").ToString("0.000"));
        check(m("30-selective-acc") >= m("10-centroid") - 0.01,
            "training-max: selective " + m("30-selective-acc").ToString("0.000") +
            " coverage " + m("30-coverage").ToString("0.000") +
            " ood-reject " + m("30-ood-reject").ToString("0.000"));
        check(m("31-ndcg5-reranked") > 0.70, "training-max: ndcg5 " + m("31-ndcg5").ToString("0.000"));
        check(m("32-tuned-knn") > 0.65,
            "training-max: tuned knn k=" + m("32-best-k") + " " +
            m("32-tuned-knn").ToString("0.000"));
        check(m("33-pruned-quantized") >= m("10-centroid") - 0.05,
            "training-max: pruned/quantized " +
            m("33-pruned-quantized").ToString("0.000") + " keep " +
            m("33-keep-ratio").ToString("0.000"));
        check(m("34-snapshot") > 0.65,
            "training-max: snapshot " + m("34-snapshot").ToString("0.000"));
        check(m("35-interleaved") >= m("35-blocked") - 0.05,
            "training-max: interleaved " + m("35-interleaved").ToString("0.000") +
            " vs blocked " + m("35-blocked").ToString("0.000"));
        check(m("36-spaced-retention") > m("36-massed-retention"),
            "training-max: spaced retention " +
            m("36-spaced-retention").ToString("0.000") + " vs massed " +
            m("36-massed-retention").ToString("0.000"));
        check(m("37-label-smoothing") > 0.65,
            "training-max: label smoothing " +
            m("37-label-smoothing").ToString("0.000"));
        check(m("38-no-bigram") > 0.60,
            "training-max: no-bigram ablation " +
            m("38-no-bigram").ToString("0.000") + " name-only " +
            m("38-name-only").ToString("0.000"));
        check(m("39-domain-adapted") > 0.80,
            "training-max: domain adapted " + m("39-domain-adapted").ToString("0.000"));
        check(report.Metrics.ContainsKey("39-domain-transfer"),
            "training-max: domain transfer measured " +
            (report.Metrics.ContainsKey("39-domain-transfer")
                ? m("39-domain-transfer").ToString("0.000") : "missing"));
        check(m("40-meta-selective") >= m("40-global-selective") - 0.02,
            "training-max: meta-threshold " +
            m("40-meta-selective").ToString("0.000"));

        // Production ensemble hint is live.
        double confidence;
        string hint = TrainingModesMax.PredictSkill(
            "برم یک دیتابیس دوکان بساز", out confidence);
        check(!string.IsNullOrEmpty(hint),
            "training-max: production ensemble hint " + (hint ?? "null"));

        // Expanded trainer exercise modes (8-15 beyond original seven).
        var rows = KnowledgeCorpus.Snapshot();
        var cycle = TrainerExercises.RunCycle(rows, 5);
        Console.WriteLine("trainer-max: " + cycle.Summary());
        check(cycle.Exercises > 75000,
            "trainer-max: exercises " + cycle.Exercises);
        foreach (var mode in new[]
        {
            "cloze", "typo-robust", "cross-lingual", "paraphrase",
            "contrast-pair", "plan-sequence", "abstain-ood",
            "confidence-calibration",
        })
            check(cycle.ByMode.ContainsKey(mode) && cycle.ByMode[mode] > 1000,
                "trainer-max: mode " + mode + " " +
                (cycle.ByMode.ContainsKey(mode) ? cycle.ByMode[mode] : 0));
        eq(43, cycle.ByMode.Count, "trainer-max: 43 exercise modes");
    }
}
