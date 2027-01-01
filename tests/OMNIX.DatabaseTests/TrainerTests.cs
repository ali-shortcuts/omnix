using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Logging;

internal static class TrainerTests
{
    public static void Run(Action<bool,string> check, Action<object,object,string> eq)
    {
        var rows=KnowledgeCorpus.Snapshot();
        eq(21022,rows.Count,"trainer: collector 17706 + existing 1852 + catalogue 1464 embedded");
        // Office common-API regression: 1685 collector 'Office' records
        // embed host='any' (CanonicalHost rejects 'Office') and load;
        // host-filtered search from any host still surfaces them.
        // (1186 -> 1685 trainer 2026-12-27: +499 Project task/resource
        // fields + EventType Office records ingested; count verified
        // against corpus file.)
        eq(1685,rows.Count(r=>(string)r["host"]=="any"&&
            ((string)r["id"]).StartsWith("office-")),
            "trainer: office common records load as host any");
        check(KnowledgeCorpus.Search("Excel","CoercionType",0)
            .Contains("coercion_type_js"),
            "trainer: office common record searchable from Excel");
        check(KnowledgeCorpus.Search("Word","CoercionType",0)
            .Contains("coercion_type_js"),
            "trainer: office common record searchable from Word");
        var report=TrainerExercises.RunCycle(rows,5);
        check(report.Exercises>20000,"trainer: diverse exercises "+report.Summary());
        foreach(var mode in new[]{"recall","reverse","hard-negative","host-routing","version-gate","safety","composition","identity-hash","structured-audit","wide-database","partial-failure","rescue-watermark","malformed-events","omitted-counts","duplicate-id-audit","integral-elapsed","integral-identity","provider-evidence","exact-counts","typed-particles","secret-shapes","generic-counters","retry-classification"})
            check(report.ByMode.ContainsKey(mode)&&report.ByMode[mode]>1000,"trainer: mode "+mode);
        var ex=TrainerExercises.Build(rows);
        check(ex.Zip(ex.Skip(1),(a,b)=>a.Difficulty<=b.Difficulty).All(x=>x),"trainer: curriculum easy-to-hard");
        check(ex.Select(e=>TrainerExercises.Fold(e,5)).Distinct().Count()==5,"trainer: five folds");
        var hard=ex.First(e=>e.Mode=="hard-negative");
        check(TrainerExercises.Grade(hard,hard.Expected),"trainer: grade correct");
        check(!TrainerExercises.Grade(hard,hard.Negative),"trainer: grade hard negative wrong");
        check(TrainerExercises.UpdateWeight(1,false)>1&&TrainerExercises.UpdateWeight(1,true)<1,"trainer: error weighting");
        check(TrainerExercises.NextIntervalCycles(0,false)==1&&TrainerExercises.NextIntervalCycles(4,true)==16,"trainer: spaced repetition");
        var reward=new Dictionary<string,double>{{"recall",0.9},{"composition",0.9}};
        var trials=new Dictionary<string,int>{{"recall",100},{"composition",1}};
        eq("composition",TrainerExercises.SelectMode(reward,trials,101),"trainer: UCB explores weak mode");
        eq("training_retrieval_miss",MonitorIntelligence.Diagnose("training","cycle","failed","retrieval_miss").RootCause,"trainer: monitor retrieval");
        eq("training_label_conflict",MonitorIntelligence.Diagnose("training","ingest","failed","label_conflict").RootCause,"trainer: monitor conflict");
        eq("training_regression",MonitorIntelligence.Diagnose("training","cycle","failed","accuracy_drop").RootCause,"trainer: monitor regression");
        eq("training_data_gap",MonitorIntelligence.Diagnose("training","cycle","failed","corpus_gap").RootCause,"trainer: monitor data gap");

        // Corpus-generator destruction trap (predictive audit
        // 2026-12-28): generate_skills_knowledge.py kept every
        // non-regenerated kind and asserted kept==617; with
        // collector rows present it crashed after rewriting
        // 160 SKILL.md, and a naive assert fix would have
        // overwritten the corpus with 1,852 rows, destroying
        // 17,706 collector records. Pin the preservation.
        eq(17706,rows.Count(r=>r["cycle"]!=null),
            "trainer: collector cycle rows 17706 preserved");
        eq(3316,rows.Count(r=>r["cycle"]==null),
            "trainer: base+catalogue rows 3316");
        check(rows.Take(3316).All(r=>r["cycle"]==null)&&
            rows.Skip(3316).All(r=>r["cycle"]!=null),
            "trainer: base rows first, collector rows after");
        string root=FindRoot();
        string gen=File.ReadAllText(Path.Combine(root,
            "tools/generate_skills_knowledge.py"));
        int cycleAt=gen.IndexOf("if \"cycle\" in r:",
            StringComparison.Ordinal);
        int kindAt=gen.IndexOf("if r.get(\"kind\") in (",
            StringComparison.Ordinal);
        check(cycleAt>=0&&kindAt>cycleAt,
            "trainer: generator diverts collector rows before kind check");
        check(gen.Contains("return rows + catalogue + collector"),
            "trainer: generator returns base + catalogue + collector rows");
        string main=gen.Substring(gen.IndexOf("def main():",
            StringComparison.Ordinal));
        check(main.IndexOf("build_corpus(skill_ids)",
                StringComparison.Ordinal)>=0&&
            main.IndexOf("build_corpus(skill_ids)",
                StringComparison.Ordinal)<
            main.IndexOf("\"SKILL.md\"",StringComparison.Ordinal),
            "trainer: generator builds corpus before writing SKILL.md");
        string training=File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Agent/TrainingModes.cs"));
        check(training.Contains("FeatureCache.Count < 120000"),
            "trainer: feature cache cap covers 21022-record corpus");
        string attrs=File.ReadAllText(Path.Combine(root,
            ".gitattributes"));
        check(attrs.Contains("*.jsonl text eol=lf"),
            "trainer: corpus jsonl pinned to LF checkout");
    }

    private static string FindRoot()
    {
        var dir=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while(dir!=null)
        {
            if(File.Exists(Path.Combine(dir.FullName,
                    "src/OMNIX.Core/Logging/BugMonitor.cs")))
                return dir.FullName;
            dir=dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
