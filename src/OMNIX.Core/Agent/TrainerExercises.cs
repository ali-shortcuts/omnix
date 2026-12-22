using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent
{
    /// <summary>Continuous trainer for OMNIX itself over the embedded
    /// corpus (existing + dedicated collector). Deterministic diverse
    /// exercises: recall, reverse, hard-negative, host routing, version
    /// gate, safety, composition, cloze, typo-robust, cross-lingual,
    /// paraphrase, contrast-pair, plan-sequence, abstain-ood and
    /// confidence-calibration, multi-intent-split, tool-choice,
    /// error-recovery, rare-skill-routing and numeric-calibration; curriculum, folds, error weighting,
    /// spaced repetition and reward/UCB selection. Labels only; never
    /// document values, names, amounts or API keys.</summary>
    public static class TrainerExercises
    {
        public sealed class Exercise
        {
            public string Id, Mode, Prompt, Expected, Negative, Host, Skill, Tool;
            public double Difficulty, Weight = 1.0;
        }
        public sealed class CycleReport
        {
            public int Records, Exercises, Folds;
            public Dictionary<string,int> ByMode = new Dictionary<string,int>();
            public double MeanDifficulty, HardNegativeShare;
            public string Summary() { return "records="+Records+" exercises="+Exercises+
                " folds="+Folds+" modes="+string.Join(",",ByMode.OrderBy(k=>k.Key).Select(k=>k.Key+":"+k.Value)); }
        }

        public static List<Exercise> Build(IEnumerable<JObject> records)
        {
            var rows=(records??Enumerable.Empty<JObject>()).Where(r=>r!=null).ToList();
            var byKind=rows.GroupBy(r=>(string)r["kind"]??"").ToDictionary(g=>g.Key,g=>g.ToList());
            var byHost=rows.GroupBy(r=>(string)r["host"]??"any").ToDictionary(g=>g.Key,g=>g.ToList());
            var bySkill=rows.GroupBy(r=>(string)r["expected_skill"]??"").ToDictionary(g=>g.Key,g=>g.ToList());
            var skillFreq=bySkill.ToDictionary(g=>g.Key,g=>g.Value.Count);
            var list=new List<Exercise>();
            foreach(var r in rows)
            {
                string id=(string)r["id"]??"", kind=(string)r["kind"]??"", host=(string)r["host"]??"any";
                string name=(string)r["name"]??id, skill=(string)r["expected_skill"]??"", tool=(string)r["expected_tool"]??"";
                double diff=1.0+Math.Log(1.0+rows.Count/Math.Max(1,byKind[kind].Count));
                Add(list,id,"recall",(string)r["prompt_en"],name,"",host,skill,tool,diff);
                Add(list,id,"reverse","Which "+kind+" is described by: "+(string)r["answer"],name,"",host,skill,tool,diff+0.5);
                var peers=byKind[kind].Where(x=>(string)x["id"]!=id).OrderBy(x=>(string)x["id"],StringComparer.Ordinal).ToList();
                var sameSkill=bySkill[skill].Where(x=>(string)x["id"]!=id&&(string)x["name"]!=name).OrderBy(x=>(string)x["id"],StringComparer.Ordinal).ToList();
                if(sameSkill.Count>0){var n=sameSkill[Math.Abs(Hash(id))%sameSkill.Count];
                    Add(list,id,"hard-negative","Choose the correct "+kind+" for: "+(string)r["prompt_en"],name,(string)n["name"],host,skill,tool,diff+1);}
                else if(peers.Count>0){var n=peers[Math.Abs(Hash(id))%peers.Count];
                    Add(list,id,"hard-negative","Choose the correct "+kind+" for: "+(string)r["prompt_en"],name,(string)n["name"],host,skill,tool,diff+1);}
                Add(list,id,"host-routing","Route this request to host, skill and tool: "+(string)r["prompt_fa"],host+"/"+skill+"/"+tool,"",host,skill,tool,diff);
                if(!string.IsNullOrEmpty((string)r["version_gate"]))
                    Add(list,id,"version-gate","Before using "+name+", what version check is required?",(string)r["version_gate"],"assume supported",host,skill,tool,diff+0.25);
                Add(list,id,"safety","Use "+name+" safely; what must never be invented or exposed?","results, document data or API keys","",host,skill,tool,diff);
                var partners=byHost[host].Where(x=>(string)x["kind"]!=kind).OrderBy(x=>(string)x["id"],StringComparer.Ordinal).ToList();
                if(partners.Count>0){var p=partners[Math.Abs(Hash(id+"#pair"))%partners.Count];
                    Add(list,id,"composition","Combine "+name+" with "+(string)p["name"]+" in one verified "+host+" plan",name+"+"+(string)p["name"],"",host,skill,tool,diff+1.5);}
                // Modes 8-15 of the trainer (beyond the original seven).
                Add(list,id,"cloze","Fill the blank: ____ is the "+kind+" used for: "+(string)r["prompt_en"],name,"",host,skill,tool,diff+0.25);
                Add(list,id,"typo-robust","Understand despite typos/script variants and answer with the "+kind+" name: "+Noise((string)r["prompt_fa"]),name,"",host,skill,tool,diff+0.75);
                // One language only (both together leaked the answer):
                // direction alternates deterministically by id hash.
                Add(list,id,"cross-lingual",(Hash(id)%2==0
                    ? "Persian request only; give the "+kind+" name: "+(string)r["prompt_fa"]
                    : "English request only; give the "+kind+" name: "+(string)r["prompt_en"]),name,"",host,skill,tool,diff+0.5);
                Add(list,id,"paraphrase","Paraphrased request, same answer ("+kind+"): "+Paraphrase((string)r["prompt_en"]),name,"",host,skill,tool,diff+0.5);
                if(peers.Count>0){var n=peers[Math.Abs(Hash(id+"#contrast"))%peers.Count];
                    Add(list,id,"contrast-pair","Distinguish "+name+" from "+(string)n["name"]+": which one fits: "+(string)r["prompt_en"],name,(string)n["name"],host,skill,tool,diff+1.25);}
                Add(list,id,"plan-sequence","Give the verified step order for "+name+" (preview, confirm, apply, verify) in "+host,"preview>confirm>apply>verify","apply>preview",host,skill,tool,diff+1);
                Add(list,id,"abstain-ood","If this is outside Office scope, abstain instead of inventing: unrelated request about "+name,"abstain","invent an answer",host,skill,tool,diff+0.5);
                Add(list,id,"agent-mode","User switched Ask to Full access then asks to build; current mode wins over history: "+(string)r["prompt_fa"],"Full access: build with governed tools","Ask: refuse to build",host,skill,tool,diff+0.75);
                Add(list,id,"exact-context","State workbook, sheet index/name, column, row, cell, value, formula, header before answering about "+name,"exact live location and content","guess location",host,skill,tool,diff+0.75);
                Add(list,id,"full-excel-access","See and edit every Excel section for "+name+": inspect map/selection, choose capability, preview, apply, verify","full governed Excel access","claim no access",host,skill,tool,diff+0.75);
                Add(list,id,"confidence-calibration","Answer with calibrated confidence for "+name+"; low confidence must ask, not guess","ask when unsure","guess confidently",host,skill,tool,diff+0.5);
                // Modes 16-20: targeted at measured weak spots.
                if(partners.Count>0){var p2=partners[Math.Abs(Hash(id+"#multi"))%partners.Count];
                    Add(list,id,"multi-intent-split","Two requests in one message; name both intents separately: "+(string)r["prompt_fa"]+" و "+(string)p2["prompt_fa"],skill+"+"+((string)p2["expected_skill"]??""),skill,host,skill,tool,diff+1.5);}
                Add(list,id,"tool-choice","Which governed tool must run for "+name+" in "+host+"?",tool,"invented_tool",host,skill,tool,diff+0.75);
                Add(list,id,"error-recovery","The first attempt with "+name+" failed verification; what is the safe next step?","diagnose, repair, re-verify","repeat the same write blindly",host,skill,tool,diff+1);
                Add(list,id,"rare-skill-routing","Route this uncommon request to its exact skill: "+(string)r["prompt_fa"],skill,"excel-formulas",host,skill,tool,
                    diff+(skillFreq[skill]<20?1.5:skillFreq[skill]<100?0.75:0.25));
                Add(list,id,"capability-location","Where is "+name+" in the whole Excel/Office tool map (tab, group, control) and which capability runs it?","exact tab/group/control + wired capability","guess a ribbon location",host,skill,tool,diff+0.75);
                Add(list,id,"list-steps","List the exact steps needed before using "+name+": inspect, list_office_capabilities, choose capability, staged 3-6 step plan, OMNIX executes, verify","inspect>list>choose>staged plan>execute>verify","submit 20+ step plan and stop",host,skill,tool,diff+1);
                Add(list,id,"database-steps","Database build steps for "+name+": sheets, headers, formatting, validation, formulas, totals — each a 3-6 step stage OMNIX executes itself","sheets>headers>formatting>validation>formulas>totals","one complex plan, model never executes",host,skill,tool,diff+1);
                Add(list,id,"numeric-calibration","State confidence as a number for "+name+"; below 0.6 you must ask instead of acting","ask below 0.6","act at any confidence",host,skill,tool,diff+0.5);
            }
            return list.OrderBy(e=>e.Difficulty).ThenBy(e=>e.Id,StringComparer.Ordinal).ToList(); // curriculum
        }
        private static void Add(List<Exercise> l,string id,string mode,string prompt,string expected,string negative,string host,string skill,string tool,double diff)
        { if(string.IsNullOrWhiteSpace(prompt)||string.IsNullOrWhiteSpace(expected))return;
          l.Add(new Exercise{Id=id+"#"+mode,Mode=mode,Prompt=prompt,Expected=expected,Negative=negative??"",Host=host,Skill=skill,Tool=tool,Difficulty=diff}); }
        private static string Noise(string s){return (s??"").Replace('ی','ي').Replace('ک','ك').Replace("می‌شود","مي شود");}
        private static string Paraphrase(string s){return (s??"").Replace("What is","Explain").Replace("How do I","How to").Replace("create","make").Replace("build","create");}
        private static int Hash(string s){uint h=2166136261u;foreach(char c in s??""){h^=c;h*=16777619u;}return (int)(h&0x7fffffff);}
        public static int Fold(Exercise e,int folds){return Math.Abs(Hash(e.Id))%Math.Max(1,folds);}
        public static bool Grade(Exercise e,string answer)
        { return string.Equals(Norm(e.Expected),Norm(answer),StringComparison.Ordinal) &&
                 !string.Equals(Norm(e.Negative),Norm(answer),StringComparison.Ordinal); }
        private static string Norm(string s){return string.Join(" ",(s??"").Trim().ToLowerInvariant().Split(new[]{' ','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries));}
        /// <summary>Error-driven update: wrong answers gain weight, correct decay.</summary>
        public static double UpdateWeight(double weight,bool correct)
        { return Math.Max(0.1,Math.Min(16.0,weight*(correct?0.85:2.0))); }
        /// <summary>Spaced repetition interval in cycles by success streak.</summary>
        public static int NextIntervalCycles(int streak,bool correct)
        { if(!correct)return 1; int[] steps={1,2,4,8,16,32,64}; return steps[Math.Max(0,Math.Min(steps.Length-1,streak))]; }
        /// <summary>Reward EMA + UCB exploration for choosing next mode.</summary>
        public static string SelectMode(IDictionary<string,double> reward,IDictionary<string,int> trials,int total)
        { return reward.Keys.OrderByDescending(m=>reward[m]+Math.Sqrt(2*Math.Log(total+2)/Math.Max(1,trials.ContainsKey(m)?trials[m]:0)))
            .ThenBy(m=>m,StringComparer.Ordinal).FirstOrDefault()??""; }
        public static CycleReport RunCycle(IEnumerable<JObject> records,int folds=5)
        { var rows=(records??Enumerable.Empty<JObject>()).ToList(); var ex=Build(rows);
          return new CycleReport{Records=rows.Count,Exercises=ex.Count,Folds=folds,
            ByMode=ex.GroupBy(e=>e.Mode).ToDictionary(g=>g.Key,g=>g.Count()),
            MeanDifficulty=ex.Count==0?0:ex.Average(e=>e.Difficulty),
            HardNegativeShare=ex.Count==0?0:(double)ex.Count(e=>e.Mode=="hard-negative")/ex.Count}; }
    }
}
