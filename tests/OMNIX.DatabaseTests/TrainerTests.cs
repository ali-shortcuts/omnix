using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Logging;

internal static class TrainerTests
{
    public static void Run(Action<bool,string> check, Action<object,object,string> eq)
    {
        var rows=KnowledgeCorpus.Snapshot();
        eq(9543,rows.Count,"trainer: collector 7692 + existing 1851 embedded");
        var report=TrainerExercises.RunCycle(rows,5);
        check(report.Exercises>20000,"trainer: diverse exercises "+report.Summary());
        foreach(var mode in new[]{"recall","reverse","hard-negative","host-routing","version-gate","safety","composition"})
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
    }
}
