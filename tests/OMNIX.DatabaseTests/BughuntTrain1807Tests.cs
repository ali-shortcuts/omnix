using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent;

// Bug-hunt 1807 (training/collector/knowledge lane) regressions:
// fa/en search tokenization, leakage-safe group split, augmentation
// no-op duplicates, deterministic tie-breaks, corpus count honesty.
internal static class BughuntTrain1807Tests
{
    public static void Run(Action<bool, string> check,
        Action<object, object, string> eq)
    {
        // Count honesty: validation must not drop any bundled record.
        eq(21022, KnowledgeCorpus.Count,
            "bh1807: corpus still loads 21022 valid records");

        // Punctuation attached to an exact function name used to match
        // nothing ("SUMIFS," -> 0 matches although the record exists).
        string punct = KnowledgeCorpus.Search("Excel", "SUMIFS,", 0);
        check(punct.Contains("SUMIFS") && !punct.Contains("matches=0"),
            "bh1807: search 'SUMIFS,' finds SUMIFS");
        string qmark = KnowledgeCorpus.Search("Excel", "sumifs?", 0);
        check(!qmark.Contains("matches=0"),
            "bh1807: search 'sumifs?' finds matches");

        // Arabic-script query (ي + ZWNJ) must fold to the Persian record.
        string arabic = KnowledgeCorpus.Search("Excel", "مي‌شود", 0);
        check(!arabic.Contains("matches=0"),
            "bh1807: search Arabic-script مي‌شود finds matches");

        // Duplicate query tokens count once: same match count.
        string once = KnowledgeCorpus.Search("Excel", "SUMIFS", 0);
        string twice = KnowledgeCorpus.Search("Excel", "SUMIFS SUMIFS", 0);
        eq(Matches(once), Matches(twice),
            "bh1807: duplicate query token does not change matches");

        // Exact function name ranks first, ahead of substring mentions.
        string sum = KnowledgeCorpus.Search("Excel", "SUM", 0);
        int first = sum.IndexOf("- [", StringComparison.Ordinal);
        check(first >= 0 && sum.Substring(first).Contains("SUM"),
            "bh1807: exact SUM surfaces first");
        string dotted = KnowledgeCorpus.Search("Excel",
            "Table.SelectRows", 0);
        check(dotted.Contains("Table.SelectRows"),
            "bh1807: dotted PowerQuery name retrievable");

        // Host schema drift ("Powerpoint" in 15 records) canonicalized:
        // PowerPoint host search reaches skill-routing records.
        string ppt = KnowledgeCorpus.Search("PowerPoint",
            "presentation story", 0);
        check(!ppt.Contains("matches=0"),
            "bh1807: PowerPoint host search finds presentation story");
        // Unknown host fails closed to "any" records only, never all.
        string unknown = KnowledgeCorpus.Search("Outlook", "SUMIFS", 0);
        check(Matches(unknown) < Matches(once),
            "bh1807: unknown host does not return Excel records");

        // Leakage-safe split: duplicate/near-duplicate texts (script,
        // punctuation, case variants) always share a side.
        string a = "What does the VALUE error mean? مقدار خطا";
        string b = "what does the value error mean مقدار خطا";
        eq(TrainingModes.GroupKey(a), TrainingModes.GroupKey(b),
            "bh1807: group key folds case/punctuation");
        eq(TrainingModes.IsHeldOutText(a), TrainingModes.IsHeldOutText(b),
            "bh1807: duplicate prompts share train/test side");
        eq(TrainingModes.IsHeldOutText("مي‌شود"),
           TrainingModes.IsHeldOutText("می شود"),
            "bh1807: script variants share train/test side");

        // No duplicate normalized text crosses the real split.
        var all = TrainingModes.FromCorpus();
        var trainKeys = new HashSet<string>(all
            .Where(e => !TrainingModes.IsHeldOutText(e.Text))
            .Select(e => TrainingModes.GroupKey(e.Text)));
        int leaked = all.Count(e => TrainingModes.IsHeldOutText(e.Text) &&
            trainKeys.Contains(TrainingModes.GroupKey(e.Text)));
        eq(0, leaked, "bh1807: zero normalized duplicates leak into test");

        // Augmentation: no variant is normalized-identical to its
        // source or to another variant with the same skill (the old
        // script variant normalized back to the original and inflated
        // AugmentedCount with feature-identical copies).
        var augmented = TrainingModes.Augment(all);
        var seen = new HashSet<string>();
        int dupVariants = 0;
        foreach (var e in augmented)
            if (!seen.Add(e.Skill + "|" + TrainingModes.GroupKey(e.Text)))
                dupVariants++;
        eq(0, dupVariants, "bh1807: augmented variants are unique");
        check(augmented.Count > 0,
            "bh1807: augmentation still expands " + augmented.Count);


        // Identical training text must never carry conflicting labels
        // (7 groups did: VALUE/DATE/RANGE/... as error vs DAX vs
        // PowerQuery with byte-identical prompts).
        int conflicting = all.GroupBy(e => GroupKeyOf(e))
            .Count(gr => gr.Select(e => e.Skill).Distinct().Count() > 1);
        eq(0, conflicting,
            "bh1807: no identical text with conflicting skill labels");

        // Augmented variants never duplicate a source example.
        var sourceKeys = new HashSet<string>(all.Select(
            e => e.Skill + "|" + TrainingModes.GroupKey(e.Text)));
        eq(0, augmented.Count(e => sourceKeys.Contains(
                e.Skill + "|" + TrainingModes.GroupKey(e.Text))),
            "bh1807: augmented variants never copy a source example");

        // Deterministic tie-break: equal scores pick ordinal-first,
        // regardless of dictionary insertion order.
        var outcomes = new TrainingModes.OutcomeWeights();
        var tied = new Dictionary<string, double>
            { { "zebra", 1.0 }, { "alpha", 1.0 }, { "mid", 1.0 } };
        eq("alpha", outcomes.Choose(tied),
            "bh1807: outcome tie-break is ordinal-deterministic");
        var nb = new TrainingModes.NaiveBayes();
        nb.Train(new[]
        {
            new TrainingModes.Example { Id = "1", Text = "same words",
                Skill = "zebra" },
            new TrainingModes.Example { Id = "2", Text = "same words",
                Skill = "alpha" },
        });
        eq("alpha", nb.Predict("same words"),
            "bh1807: NB tie-break is ordinal-deterministic");
    }

    private static string GroupKeyOf(TrainingModes.Example e)
    {
        return TrainingModes.GroupKey(e.Text);
    }

    private static int Matches(string searchOutput)
    {
        int i = searchOutput.IndexOf("matches=", StringComparison.Ordinal);
        if (i < 0) return -1;
        int j = i + "matches=".Length, k = j;
        while (k < searchOutput.Length && char.IsDigit(searchOutput[k])) k++;
        return int.Parse(searchOutput.Substring(j, k - j));
    }
}
