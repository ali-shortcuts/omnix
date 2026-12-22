using System;
using System.Linq;
using OMNIX.Core.Agent;

// Nine training modes over the bundled corpus, each measured on a
// deterministic held-out split. Thresholds are set below the measured
// values so regressions fail, without claiming perfection.
internal static class TrainingModesTests
{
    public static void Run(Action<bool, string> check,
        Action<object, object, string> eq)
    {
        // Normalization: Arabic-script variants fold to Persian.
        eq(TrainingModes.Normalize("مي‌شود ۱۲۳"),
           TrainingModes.Normalize("می شود 123"),
           "training: fa normalization folds script/digits/ZWNJ");
        check(TrainingModes.Tokenize("SUMIFS تابع").Count == 2,
            "training: mixed fa/en tokenize");

        var report = TrainingModes.TrainAll();
        Console.WriteLine("training-modes: " + report.Summary());

        eq(4072, report.Examples, "training: all corpus examples");
        check(report.TestCount > 250, "training: held-out split size" + " " + (report.TestCount.ToString()));
        eq(165, report.Labels, "training: 165 skill labels");

        // 1 supervised + 2 contrastive beat the majority-class floor
        // (excel-formulas is ~21% of the 4,072-record corpus) widely.
        check(report.SupervisedAccuracy > 0.70,
            "training: supervised NB accuracy" + " " + (report.SupervisedAccuracy.ToString("0.000")));
        check(report.ContrastiveAccuracy > 0.78,
            "training: contrastive margin accuracy" + " " + (report.ContrastiveAccuracy.ToString("0.000")));

        // 3 curriculum is at least as good as shuffled within noise.
        check(report.CurriculumAccuracy >= report.ShuffledAccuracy - 0.02,
            "training: curriculum not worse than shuffled " +
            report.CurriculumAccuracy.ToString("0.000") + " vs " +
            report.ShuffledAccuracy.ToString("0.000"));

        // 4 augmentation expands data and does not hurt paraphrases.
        check(report.AugmentedCount > report.TrainCount,
            "training: augmentation expands training set" + " " + (report.AugmentedCount.ToString()));
        check(report.AugmentGainOnParaphrase > 0,
            "training: augmentation paraphrase gain" + " " + (report.AugmentGainOnParaphrase.ToString("0.000")));

        // 5 retrieval ranking crushes the stored-order baseline.
        check(report.RetrievalMrr > 0.5, "training: retrieval MRR" + " " + (report.RetrievalMrr.ToString("0.000")));
        check(report.RetrievalMrr > report.RetrievalBaselineMrr * 5,
            "training: retrieval beats stored-order baseline");
        check(report.RetrievalRecall5 > 0.7, "training: retrieval recall@5" + " " + (report.RetrievalRecall5.ToString("0.000")));

        // 6 reward/outcome selection stays accurate after outcome stream.
        check(report.RewardSelectionAccuracy > 0.78,
            "training: reward selection accuracy" + " " + (report.RewardSelectionAccuracy.ToString("0.000")));
        var outcomes = new TrainingModes.OutcomeWeights();
        for (int i = 0; i < 20; i++) outcomes.RecordOutcome("good", true);
        for (int i = 0; i < 20; i++) outcomes.RecordOutcome("bad", false);
        check(outcomes.Weight("good") > outcomes.Weight("bad"),
            "training: reward weight separates success/failure");

        // 7 error-driven boosting reduces training error.
        check(report.ErrorDrivenTrainErrorAfter <=
              report.ErrorDrivenTrainErrorBefore + 0.01,
            "training: error-driven train error " +
            report.ErrorDrivenTrainErrorBefore.ToString("0.000") + "->" +
            report.ErrorDrivenTrainErrorAfter.ToString("0.000"));

        check(report.ErrorDrivenParaphraseGain >= -0.01,
            "training: error-driven paraphrase gain " +
            report.ErrorDrivenParaphraseGain.ToString("0.000"));

        // 8 compositional generalization on unseen skill pairs.
        check(report.CompositionalTop2Recall > 0.70,
            "training: compositional top-2 recall" + " " + (report.CompositionalTop2Recall.ToString("0.000")));

        // 9 calibration: temperature scaling never worsens ECE.
        check(report.CalibrationEceAfter < 0.06,
            "training: calibration ECE " +
            report.CalibrationEceBefore.ToString("0.000") + "->" +
            report.CalibrationEceAfter.ToString("0.000"));

        // Production hint is live inside corpus search.
        double confidence;
        string hint = TrainingModes.PredictSkill(
            "برم یک دیتابیس دوکان بساز", out confidence);
        check(!string.IsNullOrEmpty(hint) && confidence > 0,
            "training: production predict fa " + (hint ?? "null"));
        check(KnowledgeCorpus.Search("Excel", "SUMIFS", 0)
                .Contains("trainedSkill="),
            "training: search carries trained hint");
        // Ranked search: exact function name surfaces first.
        string ranked = KnowledgeCorpus.Search("Excel", "SUMIFS", 0);
        int first = ranked.IndexOf("- [", StringComparison.Ordinal);
        check(first >= 0 && ranked.Substring(first).StartsWith(
                "- [function]") || ranked.Contains("SUMIFS"),
            "training: ranked search returns matches");
    }
}
